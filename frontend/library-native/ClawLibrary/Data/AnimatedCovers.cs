// 动态横幅背景（12-02 jinyu：动态封面做到游戏背景里，不是卡片封面；有就用，没有就用静态）。来源依次：
//   1. 用户自己在 Steam 里设的自定义横幅（userdata\…\config\grid\<appid>_hero.webp / .gif）本身是动图；
//   2. SteamGridDB 公开接口里这款游戏的动态横幅（1920×620 / 3840×1240，和 Steam 横幅同比例；非 NSFW / 恶搞 / 闪烁警告），取收藏最多的。
// 动图（webp 动辄几十 MB、几百帧）下好后转一次 H.264 mp4（系统转码器，硬件编码），以后播 mp4：硬件解码，几乎不占 CPU 和内存。
// 文件在 CacheDir\anim\；查过没有的记 .none（7 天后再查）。
// 12-12 jinyu「封面管理和实际用的要对齐」：封面管理 › 背景里选的就是最终的——<key>.hero.pick 里写选中的动图地址（固定用这张）
// 或 off（选了静态图，不再自动放动图）；没有这个文件 = 自动挑。<key>.hero.src 记着这个 mp4 是从哪张图转来的（封面管理打勾用）。
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json.Nodes;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage.Streams;

namespace ClawLibrary.Data;

public static class AnimatedCovers
{
    private static readonly HttpClient Http = MakeHttp();
    private static readonly HttpClient NoRedirect = MakeHttp(redirect: false);
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly Dictionary<string, Task<string?>> Pending = new();

    private static HttpClient MakeHttp(bool redirect = true)
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirect }) { Timeout = TimeSpan.FromSeconds(90) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Playrail/1.0 (+https://github.com/jinyuwang724-hue/playrail)");
        return h;
    }

    private static string Dir => Path.Combine(App.CacheDir, "anim");
    private static string KeyOf(string? platform, string id) => (platform ?? "") + "_" + string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    /// <summary>封面管理里的选择：动图地址、"off"，或 null（自动）。</summary>
    public static string? HeroPick(string? platform, string id)
    {
        try { var f = Path.Combine(Dir, KeyOf(platform, id) + ".hero.pick"); return File.Exists(f) ? File.ReadAllText(f).Trim() is { Length: > 0 } t ? t : null : null; }
        catch { return null; }
    }

    /// <summary>这个 mp4 转自哪张图（SteamGridDB 地址或 Steam 自定义横幅路径）。</summary>
    public static string? HeroSrc(string? platform, string id)
    {
        try { var f = Path.Combine(Dir, KeyOf(platform, id) + ".hero.src"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }
        catch { return null; }
    }

    /// <summary>封面管理保存：pick = 动图地址 / "off" / null（回到自动）。清掉旧的 mp4、首帧图和「没找到」记录，下次（或马上 HeroAsync）按新选择取。</summary>
    // 12-12 jinyu「加载背景太慢」：每次换选择记一代；还在下载 / 转码旧选择的任务看到换代就立刻停下，改转新选的那张，不用排队等它转完
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Gen = new();
    private static int GenOf(string key) => Gen.TryGetValue(key, out var g) ? g : 0;

    // 12-12 jinyu：下载时封面底部一条细进度条。下载占前 40 %，转码占后 60 %
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> Prog = new();
    /// <summary>这款游戏的动态背景正在下载 / 转码的进度（0–1）；没在做返回 null。</summary>
    public static double? Progress(string? platform, string id) => Prog.TryGetValue(KeyOf(platform, id), out var p) ? p : null;

    public static void SetPick(string? platform, string id, string? pick)
    {
        string key = KeyOf(platform, id);
        Gen.AddOrUpdate(key, 1, (_, g) => g + 1);
        try
        {
            Directory.CreateDirectory(Dir);
            var pf = Path.Combine(Dir, key + ".hero.pick");
            if (pick == HeroPick(platform, id) && (pick == "off" || HeroCached(platform, id) != null)) return;
            if (pick == null) File.Delete(pf); else File.WriteAllText(pf, pick);
            foreach (var ext in new[] { ".hero.mp4", ".hero.jpg", ".hero.none", ".hero.src" })
                try { File.Delete(Path.Combine(Dir, key + ext)); } catch { }
        }
        catch (Exception ex) { Log.Warn($"animated hero pick {key}: {ex.Message}"); }
    }

    /// <summary>已经转好的动态横幅 mp4（不联网、不转码）；没有返回 null。</summary>
    public static string? HeroCached(string? platform, string id)
    {
        var pk = HeroPick(platform, id);
        if (pk == "off") return null;
        // 选了某张动图、但转好的还是别的那张（旧任务转的）：当作没有，让 HeroAsync 去转选的那张
        if (pk != null && pk.StartsWith("http", StringComparison.OrdinalIgnoreCase) && HeroSrc(platform, id) is { } hs && hs != pk) return null;
        var f = Path.Combine(Dir, KeyOf(platform, id) + ".hero.mp4");
        return File.Exists(f) && new FileInfo(f).Length > 0 ? f : null;
    }

    // ---------------- 首帧图（12-03 jinyu：有动态横幅时静态横幅一下都不要出现） ----------------
    // 每个 mp4 旁边存一张 PosterAt 那一帧的 jpg：首页背景底图直接用它（和动图同尺寸、同画面），
    // 动图也从这一帧开始播，所以底图和动图第一帧完全一样，看不出「先静态再切动态」。

    /// <summary>首帧图取在第几秒：片头常是黑场淡入，取 0.5 秒处（太短的片子取 0）。动图也从这里开始播。</summary>
    public static TimeSpan PosterAt(TimeSpan duration) => duration > TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(0.5) : TimeSpan.Zero;

    private static string PosterOf(string mp4) => mp4[..^".mp4".Length] + ".jpg";

    /// <summary>已经存好的首帧图；没有返回 null。</summary>
    public static string? PosterCached(string mp4)
    {
        var p = PosterOf(mp4);
        return File.Exists(p) && new FileInfo(p).Length > 0 ? p : null;
    }

    private static readonly Dictionary<string, Task<string?>> PosterPending = new();

    /// <summary>取出首帧图（没有就从 mp4 里截一张，原尺寸）。</summary>
    public static Task<string?> PosterAsync(string mp4)
    {
        if (PosterCached(mp4) is { } hit) return Task.FromResult<string?>(hit);
        lock (PosterPending)
        {
            if (PosterPending.TryGetValue(mp4, out var t)) return t;
            t = Task.Run(() => MakePosterAsync(mp4));
            PosterPending[mp4] = t;
            t.ContinueWith(_ => { lock (PosterPending) PosterPending.Remove(mp4); });
            return t;
        }
    }

    private static async Task<string?> MakePosterAsync(string mp4)
    {
        var dst = PosterOf(mp4);
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(mp4);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var at = PosterAt(clip.OriginalDuration);
            var props = clip.GetVideoEncodingProperties();
            using var img = await comp.GetThumbnailAsync(at, (int)props.Width, (int)props.Height, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            var part = dst + ".part";
            await using (var d = File.Create(part))
            await using (var s = img.AsStreamForRead())
                await s.CopyToAsync(d);
            File.Move(part, dst, overwrite: true);
            Log.Info($"animated hero poster {Path.GetFileName(dst)} {props.Width}x{props.Height} @ {at.TotalSeconds:0.0}s");
            return dst;
        }
        catch (Exception ex) { Log.Warn($"animated hero poster {mp4}: {ex.Message}"); return null; }
    }

    /// <summary>
    /// 动图候选的预览：SteamGridDB 给动图的缩略图是 webm 小视频，图片解码器读不了——下下来取 0.5 秒处一帧存 jpg（同一个地址只做一次）。
    /// 不是视频就原样返回；取不到返回 null。
    /// </summary>
    public static async Task<string?> ThumbStillAsync(string url)
    {
        string ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
        if (ext is not (".webm" or ".mp4")) return url;
        var dir = Path.Combine(Dir, "thumbs");
        var name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..20];
        var jpg = Path.Combine(dir, name + ".jpg");
        if (File.Exists(jpg) && new FileInfo(jpg).Length > 0) return jpg;
        var vid = Path.Combine(dir, name + ext);
        try
        {
            Directory.CreateDirectory(dir);
            if (!File.Exists(vid) || new FileInfo(vid).Length == 0) await File.WriteAllBytesAsync(vid, await Http.GetByteArrayAsync(url));
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(vid);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var props = clip.GetVideoEncodingProperties();
            using var img = await comp.GetThumbnailAsync(PosterAt(clip.OriginalDuration), (int)props.Width, (int)props.Height, Windows.Media.Editing.VideoFramePrecision.NearestKeyFrame);
            await using (var d = File.Create(jpg + ".part"))
            await using (var s = img.AsStreamForRead())
                await s.CopyToAsync(d);
            File.Move(jpg + ".part", jpg, overwrite: true);
            try { File.Delete(vid); } catch { }
            return jpg;
        }
        catch (Exception ex) { Log.Warn($"animated thumb {url}: {ex.Message}"); return null; }
    }

    /// <summary>
    /// 封面管理里动图的动态预览（12-12 jinyu「动态封面要直接加载出动态的预览」）：从小视频（SteamGridDB 的 webm 缩略图，或已经转好的 mp4）
    /// 按 PreviewFps 抽前 PreviewSec 秒的帧，宽 width，存成 jpg 序列（同一个来源只抽一次）。返回帧文件，取不到返回 null。
    /// </summary>
    public const double PreviewFps = 20, PreviewSec = 3;
    public static async Task<List<string>?> PreviewFramesAsync(string src, int width = 480)
    {
        var name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(src + "|" + width)))[..20];
        var dir = Path.Combine(Dir, "previews", name);
        var done = Path.Combine(dir, "frames.txt");
        try
        {
            if (File.Exists(done))
            {
                var list = File.ReadAllLines(done).Where(File.Exists).ToList();
                if (list.Count > 1) return list;
            }
            Directory.CreateDirectory(dir);
            string vid = src;
            bool remote = src.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            if (remote)
            {
                string ext = Path.GetExtension(new Uri(src).AbsolutePath).ToLowerInvariant();
                if (ext is not (".webm" or ".mp4")) return null;
                vid = Path.Combine(dir, "src" + ext);
                if (!File.Exists(vid) || new FileInfo(vid).Length == 0) await File.WriteAllBytesAsync(vid, await Http.GetByteArrayAsync(src));
            }
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(vid);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var props = clip.GetVideoEncodingProperties();
            int h = Math.Max(2, (int)(width * (double)props.Height / Math.Max(1, props.Width)) & ~1);
            double sec = Math.Min(PreviewSec, clip.OriginalDuration.TotalSeconds - 0.05);
            int n = Math.Max(2, (int)(sec * PreviewFps));
            var times = Enumerable.Range(0, n).Select(i => TimeSpan.FromSeconds(i / PreviewFps)).ToList();
            var imgs = await comp.GetThumbnailsAsync(times, width, h, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            var outp = new List<string>();
            for (int i = 0; i < imgs.Count; i++)
            {
                var f = Path.Combine(dir, $"f{i:000}.jpg");
                using var img = imgs[i];
                await using (var d = File.Create(f))
                await using (var s = img.AsStreamForRead())
                    await s.CopyToAsync(d);
                outp.Add(f);
            }
            File.WriteAllLines(done, outp);
            if (remote) try { File.Delete(vid); } catch { }
            return outp.Count > 1 ? outp : null;
        }
        catch (Exception ex) { Log.Warn($"animated preview {src}: {ex.Message}"); return null; }
    }

    /// <summary>启动时把已经转好、还没首帧图的都补上（一次一个，后台）。</summary>
    public static void EnsurePosters()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(6000);   // 让开启动那几秒
                if (!Directory.Exists(Dir)) return;
                // 12-12：以前转出来的 mp4 有的上下颠倒（编码器把 Bgra8 当成自下而上）。那时还没有 .hero.src，删掉重转（转时会检查方向）
                foreach (var old in Directory.EnumerateFiles(Dir, "*.hero.mp4").ToList())
                    if (!File.Exists(old[..^".mp4".Length] + ".src"))
                    {
                        Log.Info($"animated hero {Path.GetFileName(old)}: no .src, re-transcode with orientation check");
                        foreach (var f in new[] { old, PosterOf(old) }) try { File.Delete(f); } catch { }
                    }
                foreach (var mp4 in Directory.EnumerateFiles(Dir, "*.hero.mp4"))
                    if (PosterCached(mp4) == null) await PosterAsync(mp4);
            }
            catch (Exception ex) { Log.Warn($"animated hero posters: {ex.Message}"); }
        });
    }

    /// <summary>找这款游戏的动态横幅（需要时下载 + 转码）。sgdbId：本地游戏识别时存下的 SteamGridDB 编号。</summary>
    public static Task<string?> HeroAsync(string? platform, string id, string? sgdbId)
    {
        if (HeroCached(platform, id) is { } hit) return Task.FromResult<string?>(hit);
        var pick = HeroPick(platform, id);
        if (pick == "off") return Task.FromResult<string?>(null);
        if (platform != "steam" && string.IsNullOrEmpty(sgdbId) && pick == null) return Task.FromResult<string?>(null);
        string key = KeyOf(platform, id);
        lock (Pending)
        {
            if (Pending.TryGetValue(key, out var t)) return t;
            t = Task.Run(() => FetchAsync(platform, id, sgdbId, key));
            Pending[key] = t;
            t.ContinueWith(_ => { lock (Pending) Pending.Remove(key); });
            return t;
        }
    }

    /// <summary>
    /// 12-12 jinyu「换了封面首页没变」：首页先按自动挑的那张在下 / 转，同时封面管理里换了选择，旧任务转完还是旧图，新请求又并进了旧任务。
    /// 现在每转完一张都对一下选择：选的动图不是这张就删掉重来，选了静态（off）就不要了。
    /// </summary>
    private static async Task<string?> FetchAsync(string? platform, string id, string? sgdbId, string key)
    {
        for (int round = 0; round < 4; round++)
        {
            int g0 = GenOf(key);
            string? mp4;
            try { mp4 = await FetchOnceAsync(platform, id, sgdbId, key, () => GenOf(key) != g0); }
            finally { Prog.TryRemove(key, out _); }
            if (GenOf(key) != g0) { Log.Info($"animated hero {key}: choice changed, switching"); continue; }
            var pick = HeroPick(platform, id);
            if (pick == "off")
            {
                if (mp4 != null) foreach (var ext in new[] { ".hero.mp4", ".hero.jpg", ".hero.src" }) try { File.Delete(Path.Combine(Dir, key + ext)); } catch { }
                return null;
            }
            if (mp4 != null && pick != null && pick.StartsWith("http", StringComparison.OrdinalIgnoreCase) && HeroSrc(platform, id) != pick)
            {
                Log.Info($"animated hero {key}: picked {pick} while {HeroSrc(platform, id)} was being made, redo");
                foreach (var ext in new[] { ".hero.mp4", ".hero.jpg", ".hero.src" }) try { File.Delete(Path.Combine(Dir, key + ext)); } catch { }
                continue;
            }
            return mp4;
        }
        return null;
    }

    private static async Task<string?> FetchOnceAsync(string? platform, string id, string? sgdbId, string key, Func<bool> cancelled)
    {
        Directory.CreateDirectory(Dir);
        var none = Path.Combine(Dir, key + ".hero.none");
        var mp4 = Path.Combine(Dir, key + ".hero.mp4");
        await Gate.WaitAsync();   // 一次只转一个
        try
        {
            if (cancelled()) return null;
            // 选择在拿到转码位之后再读（排队期间可能又换了）
            var pick = HeroPick(platform, id);
            if (pick == "off") return null;
            bool picked = pick != null && pick.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            var own = picked ? null : platform == "steam" ? UserHero(id) : null;
            if (own == null && !picked && File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(7)) return null;
            if (HeroCached(platform, id) is { } done) return done;
            string? src = own, srcUrl = own;
            if (src == null)
            {
                if (!picked && string.IsNullOrEmpty(sgdbId) && platform == "steam") sgdbId = await SgdbIdForSteam(id);
                var url = picked ? pick : string.IsNullOrEmpty(sgdbId) ? null : await PickAnimatedHero(sgdbId);
                if (url == null) { Touch(none); return null; }
                src = Path.Combine(Dir, key + ".hero.webp");
                var part = src + ".part";
                using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    await using var s = await resp.Content.ReadAsStreamAsync();
                    await using var d = File.Create(part);
                    var chunk = new byte[1 << 16];
                    long total = resp.Content.Headers.ContentLength ?? 0, have = 0;
                    Prog[key] = 0;
                    int got;
                    while ((got = await s.ReadAsync(chunk)) > 0)
                    {
                        if (cancelled()) break;
                        await d.WriteAsync(chunk.AsMemory(0, got));
                        have += got;
                        if (total > 0) Prog[key] = 0.4 * Math.Min(1, have / (double)total);
                    }
                }
                if (cancelled()) { try { File.Delete(part); } catch { } return null; }
                File.Move(part, src, overwrite: true);
                Log.Info($"animated hero {key}: {url} ({new FileInfo(src).Length / 1024} KB)");
                srcUrl = url;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // 12-12：系统编码器把 Bgra8 输入当成自下而上，出来的视频上下颠倒。这台机器上每次都这样，所以记住上次的结论、直接按它翻着转，
            // 转完再和原图比一帧核对，不对才反过来重转（以前每张都先正着转一遍、发现倒了再转一遍，慢一倍）
            bool flip = EncoderFlips;
            Action<double> step = f => Prog[key] = 0.4 + 0.6 * f;
            if (!await TranscodeAsync(src, mp4, flip, cancelled, step)) { if (!cancelled()) Touch(none); return null; }
            if (await IsFlippedAsync(src, mp4))
            {
                flip = !flip;
                EncoderFlips = flip;
                Log.Info($"animated hero {key}: came out upside down, re-transcoding with flip={flip}");
                if (!await TranscodeAsync(src, mp4, flip, cancelled, step)) { if (!cancelled()) Touch(none); return null; }
            }
            Log.Info($"animated hero {key}: mp4 {new FileInfo(mp4).Length / 1024} KB in {sw.ElapsedMilliseconds} ms");
            if (src != own) try { File.Delete(src); } catch { }
            try { if (srcUrl != null) File.WriteAllText(Path.Combine(Dir, key + ".hero.src"), srcUrl); } catch { }
            await MakePosterAsync(mp4);   // 首帧图一起做好：首页第一次换上动图时底图就是这一帧
            return mp4;
        }
        catch (Exception ex)
        {
            Log.Warn($"animated hero {key}: {ex.Message}");
            try { File.Delete(mp4); } catch { }
            return null;
        }
        finally { Gate.Release(); }
    }

    private static void Touch(string path)
    {
        try { File.WriteAllText(path, ""); File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
    }

    /// <summary>Steam appid → SteamGridDB 游戏编号：网站的 /steam/&lt;appid&gt; 会 302 到 /game/&lt;id&gt;。</summary>
    public static async Task<string?> SgdbIdForSteam(string appid)
    {
        if (!uint.TryParse(appid, out _)) return null;
        using var resp = await NoRedirect.GetAsync($"https://www.steamgriddb.com/steam/{appid}");
        var m = System.Text.RegularExpressions.Regex.Match(resp.Headers.Location?.ToString() ?? "", @"/game/(\d+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>封面管理 › 背景的动图候选：这款游戏在 SteamGridDB 上所有能用的动态横幅（和自动挑时同一套筛选），收藏多的在前。</summary>
    public static async Task<List<(string Url, string Thumb, int W, int H)>> AnimatedHeroesAsync(string? sgdbId, string? steamAppId)
    {
        var outp = new List<(string, string, int, int)>();
        try
        {
            if (string.IsNullOrEmpty(sgdbId) && !string.IsNullOrEmpty(steamAppId)) sgdbId = await SgdbIdForSteam(steamAppId);
            if (string.IsNullOrEmpty(sgdbId)) return outp;
            foreach (var a in await AnimatedHeroAssets(sgdbId))
                if (a["url"]?.GetValue<string>() is { } u)
                    outp.Add((u, a["thumb"]?.GetValue<string>() is { Length: > 0 } t ? t : u, (int?)a["width"] ?? 0, (int?)a["height"] ?? 0));
        }
        catch (Exception ex) { Log.Warn($"animated hero list {sgdbId}: {ex.Message}"); }
        return outp;
    }

    private static async Task<string?> PickAnimatedHero(string sgdbId)
        => (await AnimatedHeroAssets(sgdbId)).FirstOrDefault()?["url"]?.GetValue<string>();

    private static async Task<List<JsonNode>> AnimatedHeroAssets(string sgdbId)
    {
        if (!int.TryParse(sgdbId, out int gid)) return new();
        var body = new JsonObject
        {
            ["asset_type"] = "hero", ["game_id"] = new JsonArray(gid), ["page"] = 0, ["limit"] = 48,
            ["static"] = false, ["dimensions"] = new JsonArray("1920x620", "3840x1240"),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.steamgriddb.com/api/public/search/assets")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return new();
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        static int I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
        var best = (root?["data"]?["assets"] as JsonArray ?? new JsonArray())
            .Where(a => a != null && B(a["is_animated"]) && !B(a["nsfw"]) && !B(a["humor"]) && !B(a["epilepsy"]) && !B(a["is_deleted"])
                && (string?)a["mime"] == "image/webp" && I(a["height"]) > 0 && Math.Abs(I(a["width"]) / (double)I(a["height"]) - 3.097) < 0.08)
            .OrderByDescending(a => I(a!["hearts"]) + I(a!["upvotes"]) - I(a!["downvotes"]))
            .Select(a => a!).ToList();
        return best;
    }

    /// <summary>用户在 Steam 里给这款游戏设的自定义横幅，是 webp / gif 动图才算。</summary>
    private static string? UserHero(string appid)
    {
        try
        {
            var root = Steam.Root();
            var user = root == null ? null : Steam.UserDir(root);
            if (user == null) return null;
            foreach (var ext in new[] { ".webp", ".gif" })
            {
                var f = Path.Combine(user, "config", "grid", appid + "_hero" + ext);
                if (File.Exists(f) && IsAnimated(f)) return f;
            }
        }
        catch { }
        return null;
    }

    /// <summary>看文件头：webp 的 VP8X 带动画位、gif 不止一帧。</summary>
    private static bool IsAnimated(string f)
    {
        try
        {
            var head = new byte[32];
            using (var s = File.OpenRead(f)) s.ReadExactly(head, 0, (int)Math.Min(32, s.Length));
            if (Encoding.ASCII.GetString(head, 0, 4) == "RIFF") return Encoding.ASCII.GetString(head, 12, 4) == "VP8X" && (head[20] & 0x02) != 0;
            if (Encoding.ASCII.GetString(head, 0, 3) == "GIF")
            {
                using var st = File.OpenRead(f).AsRandomAccessStream();
                return BitmapDecoder.CreateAsync(st).AsTask().GetAwaiter().GetResult().FrameCount > 1;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// 动图 → H.264 mp4：WIC 逐帧解（增量帧它自己合成成整帧），喂给 MediaStreamSource，系统转码器编码。
    /// 宽高取偶数、最宽 1920；时间戳按每帧自己的时长。
    /// </summary>
    /// <summary>mp4 在 PosterAt 那一帧和原动图同一时刻的帧缩成 96×32 比：上下翻过来更像就是倒了。</summary>
    private static async Task<bool> IsFlippedAsync(string src, string mp4)
    {
        try
        {
            const int W = 96, H = 32;
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(mp4);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var at = PosterAt(clip.OriginalDuration);
            var tf = new BitmapTransform { ScaledWidth = W, ScaledHeight = H, InterpolationMode = BitmapInterpolationMode.Fant };
            byte[] vid;
            using (var img = await comp.GetThumbnailAsync(at, W, H, Windows.Media.Editing.VideoFramePrecision.NearestFrame))
            {
                var d = await BitmapDecoder.CreateAsync(img);
                vid = (await d.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, tf, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            }
            byte[] orig;
            using (var input = File.OpenRead(src).AsRandomAccessStream())
            {
                var dec = await BitmapDecoder.CreateAsync(input);
                uint idx = 0; double t = 0;
                while (idx + 1 < dec.FrameCount && t + FrameMs(await dec.GetFrameAsync(idx)) <= at.TotalMilliseconds) { t += FrameMs(await dec.GetFrameAsync(idx)); idx++; }
                var fr = await dec.GetFrameAsync(idx);
                orig = (await fr.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, tf, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            }
            if (vid.Length != W * H * 4 || orig.Length != W * H * 4) return false;
            long same = 0, flip = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W * 4; x++)
                {
                    if (x % 4 == 3) continue;
                    int o = orig[y * W * 4 + x];
                    same += Math.Abs(o - vid[y * W * 4 + x]);
                    flip += Math.Abs(o - vid[(H - 1 - y) * W * 4 + x]);
                }
            Log.Info($"animated hero orientation {Path.GetFileName(mp4)}: same {same} flipped {flip}");
            return flip * 10 < same * 7;
        }
        catch (Exception ex) { Log.Warn($"animated hero orientation {mp4}: {ex.Message}"); return false; }
    }

    private static bool? _encFlips;
    /// <summary>系统 mp4 编码器会不会把画面上下颠倒（试出来的，存在 anim\encflip.txt）。</summary>
    private static bool EncoderFlips
    {
        get
        {
            if (_encFlips is { } v) return v;
            try { var f = Path.Combine(Dir, "encflip.txt"); _encFlips = !File.Exists(f) || File.ReadAllText(f).Trim() != "0"; }
            catch { _encFlips = true; }
            return _encFlips.Value;
        }
        set { _encFlips = value; try { File.WriteAllText(Path.Combine(Dir, "encflip.txt"), value ? "1" : "0"); } catch { } }
    }

    private static async Task<bool> TranscodeAsync(string src, string dst, bool flip, Func<bool>? cancelled = null, Action<double>? step = null)
    {
        using var input = File.OpenRead(src).AsRandomAccessStream();
        var dec = await BitmapDecoder.CreateAsync(input);
        int n = (int)dec.FrameCount;
        if (n < 2) return false;
        double k = Math.Min(1, 1920.0 / dec.PixelWidth);
        uint w = (uint)(dec.PixelWidth * k) & ~1u, h = (uint)(dec.PixelHeight * k) & ~1u;
        var tf = new BitmapTransform { ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant };
        int frameBytes = (int)(w * h * 4);
        Log.Info($"animated hero transcode: {n} frames, {w}x{h}, first frame {FrameMs(await dec.GetFrameAsync(0))} ms");

        var props = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, w, h);
        var mss = new MediaStreamSource(new VideoStreamDescriptor(props)) { BufferTime = TimeSpan.Zero };
        int index = 0;
        TimeSpan ts = TimeSpan.Zero;
        mss.SampleRequested += (_, e) =>
        {
            var deferral = e.Request.GetDeferral();
            try
            {
                if (index >= n || cancelled?.Invoke() == true) { e.Request.Sample = null; return; }
                var frame = dec.GetFrameAsync((uint)index).AsTask().GetAwaiter().GetResult();
                int ms = FrameMs(frame);
                using var sb = frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, tf, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
                    .AsTask().GetAwaiter().GetResult();
                Windows.Storage.Streams.IBuffer buf = new Windows.Storage.Streams.Buffer((uint)frameBytes) { Length = (uint)frameBytes };
                sb.CopyToBuffer(buf);
                if (flip)
                {
                    var px = buf.ToArray();
                    var outp = new byte[px.Length];
                    int row = (int)w * 4;
                    for (int y = 0; y < h; y++) System.Buffer.BlockCopy(px, y * row, outp, ((int)h - 1 - y) * row, row);
                    buf = outp.AsBuffer();
                }
                var sample = MediaStreamSample.CreateFromBuffer(buf, ts);
                sample.Duration = TimeSpan.FromMilliseconds(ms);
                sample.KeyFrame = true;
                e.Request.Sample = sample;
                ts += sample.Duration;
                index++;
                step?.Invoke(index / (double)n);
            }
            catch (Exception ex) { Log.Warn($"animated hero frame {index}: {ex.Message}"); e.Request.Sample = null; }
            finally { deferral.Complete(); }
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Audio = null;
        profile.Video.Width = w;
        profile.Video.Height = h;
        profile.Video.Bitrate = 8_000_000;
        profile.Video.FrameRate.Numerator = 60;   // 12-12：源图常是 50 帧/秒，以前按 30 封顶
        profile.Video.FrameRate.Denominator = 1;
        var part = dst + ".part";
        bool ok;
        using (var output = File.Create(part).AsRandomAccessStream())
        {
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            var prep = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, output, profile);
            if (!prep.CanTranscode) { Log.Warn($"animated hero transcode: {prep.FailureReason}"); ok = false; }
            else { await prep.TranscodeAsync(); ok = index >= n; }
        }
        if (!ok) { try { File.Delete(part); } catch { } return false; }
        File.Move(part, dst, overwrite: true);
        return true;
    }

    private static int FrameMs(BitmapFrame frame)
    {
        try
        {
            var p = frame.BitmapProperties.GetPropertiesAsync(new[] { "/ANMF/FrameDuration" }).AsTask().GetAwaiter().GetResult();
            if (p.TryGetValue("/ANMF/FrameDuration", out var v) && Convert.ToInt32(v.Value) is > 0 and var ms) return Math.Max(16, ms);
        }
        catch { }
        try
        {
            var p = frame.BitmapProperties.GetPropertiesAsync(new[] { "/grctlext/Delay" }).AsTask().GetAwaiter().GetResult();
            if (p.TryGetValue("/grctlext/Delay", out var v) && Convert.ToInt32(v.Value) is > 0 and var cs) return Math.Max(20, cs * 10);
        }
        catch { }
        return 50;
    }
}
