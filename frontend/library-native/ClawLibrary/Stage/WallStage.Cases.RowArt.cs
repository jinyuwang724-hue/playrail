// 「单行」样式 › 编辑 › 封面管理（照 Cocoon 的 Game artwork 页）：
//   标题栏中间是 LB / RB 切换的分段胶囊「封面 / 背景 / 标志」；
//   左栏选来源（SteamGridDB、Steam 官方、本地图片），选中的那项是一张浮起来的白卡；
//   右栏上方灰底条里是现在用着的那张，下面是候选网格；在网格里按 A 换上，Y ✓ 保存（Steam 游戏设成 Steam 的自定义图，
//   本地游戏存进本地游戏再同步到 Steam——和原来游戏设置页 › 封面同一套 AgDraft / AgEmbedSave）。
// 本地图片不弹 Windows 选文件窗口：直接列出图片、视频、下载、桌面这几个文件夹里的图。
using System.Numerics;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class RaState
    {
        public AgDraft? D;
        public int Tab;                // 0 封面、1 背景、2 标志
        public int Zone;               // 0 来源、1 网格
        public int Src;                // 来源下标（RaSources）
        public int Idx;                // 网格里的焦点
        public int Scroll;             // 网格第一行
        public bool Busy;
        public string Status = "";
        public List<string>? Local;
        public readonly Dictionary<string, int> Orig = new();
        public readonly HashSet<string> Searched = new();
        /// <summary>背景候选里哪些是动图（SteamGridDB 地址）。</summary>
        public readonly HashSet<string> Anim = new();
        /// <summary>首页现在放的是动态背景：「现在用的」那张就是它的首帧图；CurAnimSrc = 它转自哪张图。</summary>
        public bool CurAnim;
        public string? CurAnimSrc;
        public string? CurAnimMp4;
        /// <summary>动图的动态预览帧（键 = 候选地址；"cur" = 首页正在放的那个 mp4）。</summary>
        public readonly Dictionary<string, List<CanvasBitmap>> Frames = new();
        /// <summary>还在保存 / 下载转码的图种（预览上转圈）。</summary>
        public readonly HashSet<string> Saving = new();
        public bool Ticking, NeedTick;
        public int HeroSeq;
        public RsPage? Page;
        /// <summary>动图候选的预览小视频（候选地址 → webm），画到哪格才去抽帧；最近画过的时间（超过上限先放掉看不见的）。</summary>
        public readonly Dictionary<string, string> FrameSrc = new();
        public readonly HashSet<string> FrameReq = new();
        public readonly Dictionary<string, long> FrameUse = new();
        public long StatT0, StatTicks, StatDraw; public int StatN;
        /// <summary>静态部分（左栏、底卡、静态图、角标）画好的整张图：动画帧只在它上面画会动的（动图、流光）。</summary>
        public CanvasRenderTarget? Cache;
        public bool InTick;
        public LibraryItem? G;
        /// <summary>进度条画出来的值（往真实进度追，不跳）。</summary>
        public double ShownProg = -1;
    }

    private const int RaFrameSets = 8;

    // 11-29：统一 Steam 标准五种图（竖封面 600×900、横封面 920×430、背景 3840×1240、标志、图标），页签下写标准尺寸
    private static readonly (string Kind, string Title)[] RaKinds = { ("p", "竖封面"), ("header", "横封面"), ("hero", "背景"), ("logo", "标志"), ("icon", "图标") };
    private const float RaLeftX = 124, RaLeftW = 584, RaRightX = 728, RaRightW = 1068, RaTop = 196, RaBottom = 1100;
    private const float RaPrevH = 250;
    // 12-12 jinyu「封面预览的尺寸太小了」：每种图一行放几张按比例定，背景两张一行、横封面 / 标志三张
    private static int RaCols = 5;
    private static int RaColsFor(string kind) => kind switch { "hero" => 2, "header" => 3, "logo" => 3, _ => 5 };

    private List<string> RaSources(RaState a)
    {
        var list = new List<string> { "SteamGridDB" };
        if (a.D is { } d && d.Official.ContainsKey(RaKinds[a.Tab].Kind)) list.Add("Steam 官方");
        list.Add("本地图片");
        return list;
    }

    private RsPage RaPage(LibraryItem g)
    {
        var a = new RaState();
        RsPage page = null!;
        page = new RsPage
        {
            Title = "封面管理",
            Build = () => new(),
            Paint = ds => RaPaint(ds, a),
            PaintHeaderExtra = ds => CaPaintKindTabs(ds, a.Tab),
            Move = dir => RaMove(a, dir),
            Activate = () => RaActivate(a, g),
            Tab = delta => { a.Tab = (a.Tab + delta + RaKinds.Length) % RaKinds.Length; a.Idx = 0; a.Scroll = 0; a.Src = Math.Min(a.Src, RaSources(a).Count - 1); },
            // 12-12 jinyu：按 A 选中就静默保存、马上生效，不再按 Y 保存
            NoY = true,
        };
        a.Page = page;
        a.G = g;
        foreach (var old in _raFrames) old.Dispose();
        _raFrames.Clear();
        _ = RaLoad(a, g);
        return page;
    }

    /// <summary>草稿：本地游戏用本地游戏那份；Steam 游戏读现在用着的图（和 GsArtLoad 一样）。</summary>
    private async Task RaLoad(RaState a, LibraryItem item)
    {
        a.Busy = true;
        a.Status = "正在读取…";
        try
        {
            await LgRefresh();
            var local = LgGames().FirstOrDefault(x => Str(x["id"]) == item.Id);
            AgDraft d;
            if (local != null) d = AgDraftOf(local);
            else
            {
                d = new AgDraft { Id = item.Id, Name = item.Title, Exe = "", Query = item.Title, SteamArt = true, Steam = true };
                foreach (var (kind, _) in AgKinds) { d.Cands[kind] = new(); d.Pick[kind] = -1; }
                _agent ??= new AgentClient();
                if (await _agent.CallLong("game_art_get", 20, new JsonObject { ["id"] = item.Id, ["platform"] = item.Platform, ["title"] = item.Title }) is JsonObject r && r["art"] is JsonObject art)
                    foreach (var (kind, _) in AgKinds)
                        if (Str(art[kind]) is { Length: > 0 } path) { d.Cands[kind].Add((null, path)); d.Pick[kind] = 0; }
            }
            // 12-12 jinyu「封面管理和实际用的要对齐」：首页放着动态背景时，背景页「现在用的」就是那张动图（首帧图），不是 Steam 里的静态横幅
            if (!Reduced && AnimatedCovers.HeroCached(item.Platform, item.Id) is { } mp4 && d.Cands.TryGetValue("hero", out var hl))
            {
                string? thumb = AnimatedCovers.PosterCached(mp4) ?? (hl.FirstOrDefault(c => c.Url == null) is { Thumb.Length: > 0 } own ? own.Thumb : null);
                if (thumb != null)
                {
                    hl.RemoveAll(c => c.Url == null);
                    hl.Insert(0, (null, thumb));
                    d.Pick["hero"] = 0;
                    a.CurAnim = true;
                    a.CurAnimSrc = AnimatedCovers.HeroSrc(item.Platform, item.Id);
                    a.CurAnimMp4 = mp4;
                    RaLoadFrames(a, "cur", mp4);
                }
            }
            foreach (var (kind, _) in RaKinds) a.Orig[kind] = d.Pick.GetValueOrDefault(kind, -1);
            a.D = d;
            a.Status = "";
        }
        catch (Exception ex) { Log.Warn($"art page load: {ex.Message}"); a.Status = "没读到这款游戏的图"; }
        a.Busy = false;
        RsPaintSoon();
        // 12-12 jinyu：打开封面管理就是要换图——直接去 SteamGridDB 搜，候选列出来，不用再按一下来源
        if (a.D != null) _ = RaSearch(a, item, auto: true);
    }

    /// <summary>
    /// 保存背景（12-12）：选的是动图 → 固定用这张动图（下载 + 转码，好了首页换上）；选的是静态图 → 这款游戏不再自动放动图，静态图照旧设进 Steam / 本地游戏。
    /// </summary>
    private void RaSaveHero(RaState a, AgDraft d, LibraryItem g)
    {
        int pick = d.Pick.GetValueOrDefault("hero", -1);
        string? url = pick >= 0 && pick < d.Cands["hero"].Count ? d.Cands["hero"][pick].Url : null;
        bool anim = url != null && a.Anim.Contains(url) || url == null && a.CurAnim;
        int seq = ++a.HeroSeq;
        a.Saving.Add("hero");
        void Done() { if (seq != a.HeroSeq) return; a.Saving.Remove("hero"); RaRefreshHome(g); RsPaintSoon(); }
        if (anim)
        {
            // 动图：固定用这张（换回原来那张 = 原来的来源，没记来源就回到自动）；下载 + 转码期间预览上转圈
            AnimatedCovers.SetPick(g.Platform, g.Id, url ?? a.CurAnimSrc);
            string? sgdb = d.Sgdb;
            RaRefreshHome(g);
            _ = Task.Run(async () =>
            {
                string? mp4 = null;
                try { mp4 = await AnimatedCovers.HeroAsync(g.Platform, g.Id, sgdb); } catch (Exception ex) { Log.Warn($"art page anim {g.Id}: {ex.Message}"); }
                _dq.TryEnqueue(() => { if (mp4 == null && seq == a.HeroSeq) Toast($"「{g.Title}」的动态背景没有换上"); Done(); });
            });
        }
        else
        {
            AnimatedCovers.SetPick(g.Platform, g.Id, "off");
            RaRefreshHome(g);
            AgEmbedSave(d, "hero", () => { if (g.Platform == "steam") RaRebuildKit(g, Done); else Done(); });
        }
    }

    /// <summary>按 A 换上的那张马上保存（12-12）：背景走 RaSaveHero；其它图设进 Steam / 本地游戏，存好前预览上转圈。</summary>
    private void RaSaveKind(RaState a, AgDraft d, LibraryItem g, string kind)
    {
        if (kind == "hero") { RaSaveHero(a, d, g); return; }
        a.Saving.Add(kind);
        AgEmbedSave(d, kind, () => RaApplyArt(a, g, kind));
    }

    /// <summary>
    /// 12-12 jinyu「竖封面在封面管理里换了，首页没变」：首页卡面用的是游戏库自己做的封面套件（Art 目录里的 p/q/v… jpg），
    /// 换图后不会重做，图片缓存也按路径记着旧图。存好以后：竖封面 / 背景 → 用新图重做套件；横封面 → 不认旧路径；
    /// 然后首页上这款的卡面等新图解码好原地换上。做完才停流光。
    /// </summary>
    private void RaApplyArt(RaState a, LibraryItem g, string kind)
    {
        void Done() { a.Saving.Remove(kind); RsPaintSoon(); }
        if (g.Platform != "steam") { Done(); return; }   // 本地游戏：保存后 LgRefresh 会换新目录重做套件
        string id = g.Id;
        if (kind is "p" or "hero") { RaRebuildKit(g, Done); return; }
        if (kind == "header")
        {
            // 横封面：Steam 原地覆盖 grid\<id>.png，按地址取图会拿到旧的——复制一份到新地址给这次运行用（重启后照常读 grid）
            _csWide.Remove(id);
            string? src = LocalGames.ArtFile("steam-" + id, "") ?? CsWideArt(g);
            if (src != null)
                try
                {
                    var dir = Path.Combine(ArtRoot, id);
                    Directory.CreateDirectory(dir);
                    foreach (var old in Directory.GetFiles(dir, "wide-*")) try { File.Delete(old); } catch { }
                    var copy = Path.Combine(dir, "wide-" + DateTime.UtcNow.Ticks.ToString("x") + Path.GetExtension(src));
                    File.Copy(src, copy, true);
                    _csWide[id] = copy;
                }
                catch (Exception ex) { Log.Warn($"art page header copy {id}: {ex.Message}"); }
            CsRefreshArt(id);
        }
        else if (kind == "logo")
        {
            // 片名区的标志：清掉它记的「已经画过这款」，重新读图
            foreach (var ri in _ri.Values) ri.Key = "~";
            if (_cs?.Page is { } pg) RiFollow(pg, 0);
        }
        Done();
    }

    private void RaRebuildKit(LibraryItem g, Action? done)
    {
        string id = g.Id, kitRoot = Path.Combine(ArtRoot, id), ver = "r" + DateTime.UtcNow.Ticks.ToString("x"), dir = Path.Combine(kitRoot, ver);
        string? root = _steamRoot, user = _steamUser;
        double fx = g.SeedFx; string? color = g.SeedColor;
        _ = Task.Run(async () =>
        {
            ArtKit? kit = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // 刚下载的原图（agent 存在 local-games\art\steam-<appid>…）优先：Steam 写 grid 可能晚一点
                var src = root != null ? Steam.ArtSources(root, user, id) : (null, null);
                string? p = LocalGames.ArtFile("steam-" + id, "p") is { } lp && (src.Portrait == null || File.GetLastWriteTimeUtc(lp) >= File.GetLastWriteTimeUtc(src.Portrait)) ? lp : src.Portrait;
                string? h = LocalGames.ArtFile("steam-" + id, "_hero") is { } lh && (src.Hero == null || File.GetLastWriteTimeUtc(lh) >= File.GetLastWriteTimeUtc(src.Hero)) ? lh : src.Hero;
                kit = await ArtKitBuilder.BuildAsync(dir, p, h, fx, color);
                if (kit != null)
                {
                    File.WriteAllText(Path.Combine(kitRoot, "current.txt"), ver);
                    foreach (var old in Directory.GetDirectories(kitRoot, "r*").Where(x => !string.Equals(Path.GetFileName(x), ver, StringComparison.OrdinalIgnoreCase)))
                        try { Directory.Delete(old, true); } catch { }
                }
            }
            catch (Exception ex) { Log.Warn($"art page rebuild kit {id}: {ex.Message}"); }
            _dq.TryEnqueue(() =>
            {
                if (kit != null && !_servicesDisposed)
                {
                    Images.Forget(dir);
                    g.OwnArt = kit;
                    CsRefreshArt(id);
                    Log.Info($"art page {id}: art kit rebuilt in {sw.ElapsedMilliseconds} ms");
                }
                done?.Invoke();
            });
        });
    }

    /// <summary>首页上这款游戏的卡面换成新图：新图解码好了再换（不闪空白），旧图随后放掉。</summary>
    private void CsRefreshArt(string id)
    {
        if (_cs?.Page is { } p)
            foreach (var c in p.Cases.Values.Concat(p.Grid.Values.Select(x => x.Case)).ToList())
            {
                if (c.Item is not { } g || g.Id != id || c.Art.Brush is not Microsoft.UI.Composition.CompositionSurfaceBrush br) continue;
                bool wide = c.Size.X > c.Size.Y * 1.3f;
                string? path = wide
                    ? CsWideArt(g) ?? (g.Art is { } k1 ? (k1.Has('g') ? k1.File('g') : k1.Has('h') ? k1.File('h') : null) : null)
                    : g.Art is { } k ? (k.Has('p') ? k.File('p') : k.Has('v') ? k.File('v') : null) : null;
                if (path == null) continue;
                var old = c.Surface;
                int px = (int)Math.Ceiling(c.Size.X * CsRaster * 1.36f);
                var next = wide ? Images.Acquire(path, (int)Math.Ceiling(c.Size.X * CsRaster * 1.2f), (int)Math.Ceiling(c.Size.X * CsRaster * 0.6f)) : Images.Acquire(path, px, px * 3 / 2);
                if (next == null) continue;
                c.Surface = next;
                Images.WhenLoaded(next, () => { if (c.Surface == next) br.Surface = next; Images.Release(old); });
            }
        RefreshItem(id);
    }

    private static readonly List<CanvasBitmap> _raFrames = new();

    /// <summary>后台抽好动态预览帧、读成位图，好了挂到 a.Frames[key]。</summary>
    private void RaLoadFrames(RaState a, string key, string src)
    {
        _ = Task.Run(async () =>
        {
            var files = await AnimatedCovers.PreviewFramesAsync(src);
            if (files == null) return;
            var bmps = new List<CanvasBitmap>();
            foreach (var f in files)
                try { bmps.Add(await CanvasBitmap.LoadAsync(G.Device, f)); } catch { }
            _dq.TryEnqueue(() =>
            {
                if (_servicesDisposed || bmps.Count < 2) { foreach (var b in bmps) b.Dispose(); return; }
                a.Frames[key] = bmps;
                _raFrames.AddRange(bmps);
                // 超过上限：放掉最久没画到的（不是刚加的这组）
                while (a.Frames.Count > RaFrameSets)
                {
                    var old = a.Frames.Keys.Where(k => k != key && k != "cur").OrderBy(k => a.FrameUse.GetValueOrDefault(k)).FirstOrDefault();
                    if (old == null) break;
                    foreach (var b in a.Frames[old]) { _raFrames.Remove(b); b.Dispose(); }
                    a.Frames.Remove(old);
                    a.FrameReq.Remove(old);
                }
                RsPaintSoon();
            });
        });
    }

    /// <summary>这一刻该画的动态预览帧（循环播）；有就记下要继续重画。</summary>
    private CanvasBitmap? RaFrame(RaState a, string? key)
    {
        if (key == null) return null;
        long ms = Environment.TickCount64;
        a.FrameUse[key] = ms;
        if (!a.Frames.TryGetValue(key, out var fr) || fr.Count == 0)
        {
            // 画到这格了才去抽帧（一次全抽内存太大）
            if (a.FrameSrc.TryGetValue(key, out var src) && a.FrameReq.Add(key)) RaLoadFrames(a, key, src);
            return null;
        }
        a.NeedTick = true;
        return fr[(int)(ms * AnimatedCovers.PreviewFps / 1000 % fr.Count)];
    }

    /// <summary>
    /// 12-12 jinyu「下载的时候加一个很细的进度条，放在封面底部」：动态背景下载 + 转码的进度，压在预览图底边上一条 4 像素的紫蓝细线。
    /// 显示值每帧往真实进度追一点，不一跳一跳；还没开始下载（排队、查地址）时不画。
    /// </summary>
    private static void RaProgress(CanvasDrawingSession ds, RaState a, float x, float y, float w, float h)
    {
        if (a.G is not { } g || AnimatedCovers.Progress(g.Platform, g.Id) is not { } p) { a.ShownProg = -1; return; }
        a.ShownProg = a.ShownProg < 0 || p < a.ShownProg ? p : a.ShownProg + (p - a.ShownProg) * 0.18;
        a.NeedTick = true;
        float bx = x + 16, bw = w - 32, by = y + h - 12, bh = 4;
        ds.FillRoundedRectangle(bx, by, bw, bh, 2, 2, Color.FromArgb(90, 255, 255, 255));
        float fw = (float)(bw * Math.Clamp(a.ShownProg, 0, 1));
        if (fw < 1) return;
        bool dark = CocoonPalette.Dark;
        Color c0 = dark ? Color.FromArgb(255, 0x6C, 0xC4, 0xFF) : Color.FromArgb(255, 0x4F, 0xB3, 0xFF);
        Color c1 = dark ? Color.FromArgb(255, 0xA5, 0x8B, 0xFF) : Color.FromArgb(255, 0x7B, 0x5C, 0xFF);
        using var br = new CanvasLinearGradientBrush(ds.Device, c0, c1) { StartPoint = new Vector2(bx, 0), EndPoint = new Vector2(bx + bw, 0) };
        ds.FillRoundedRectangle(bx, by, fw, bh, 2, 2, br);
    }

    /// <summary>
    /// 等待动画（12-12 jinyu 在 demo 里选了「流光边框」）：不挡画面，沿圆角框跑一段紫蓝流光（尾巴淡出、带一层柔光），1.8 秒一圈。
    /// phase 让几个框错开。
    /// </summary>
    private void RaFlow(CanvasDrawingSession ds, float x, float y, float w, float h, float r, float phase = 0)
    {
        var dev = ds.Device;
        using var rr = CanvasGeometry.CreateRoundedRectangle(dev, x, y, w, h, r, r);
        float len = rr.ComputePathLength();
        if (len <= 0) return;
        bool dark = CocoonPalette.Dark;
        Color c0 = dark ? Color.FromArgb(255, 0x6C, 0xC4, 0xFF) : Color.FromArgb(255, 0x4F, 0xB3, 0xFF);
        Color c1 = dark ? Color.FromArgb(255, 0xA5, 0x8B, 0xFF) : Color.FromArgb(255, 0x7B, 0x5C, 0xFF);
        ds.DrawGeometry(rr, Color.FromArgb(dark ? (byte)46 : (byte)38, c1.R, c1.G, c1.B), 3);
        float head = (float)((Environment.TickCount64 % 1800 / 1800.0 + phase) % 1.0) * len;
        // 尾巴：一串采样点；叠 L 层越来越短的整条折线（每层一次合成，不会一节一节起珠子），越靠头叠得越多 → 越亮越紫
        const int M = 64, L = 12;
        float tail = len * 0.32f;
        var pts = new Vector2[M + 1];
        for (int i = 0; i <= M; i++)
        {
            float d = head - tail * (1 - i / (float)M);
            d = ((d % len) + len) % len;
            pts[i] = rr.ComputePointOnPath(d);
        }
        var flat = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Flat, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
        for (int pass = 0; pass < 2; pass++)
            for (int k = 0; k < L; k++)
            {
                int from = k * M / L;
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(pts[from]);
                for (int i = from + 1; i <= M; i++) pb.AddLine(pts[i]);
                pb.EndFigure(CanvasFigureLoop.Open);
                using var line = CanvasGeometry.CreatePath(pb);
                float t = (k + 1) / (float)L;
                var c = Color.FromArgb(pass == 0 ? (byte)14 : (byte)70, (byte)(c0.R + (c1.R - c0.R) * t), (byte)(c0.G + (c1.G - c0.G) * t), (byte)(c0.B + (c1.B - c0.B) * t));
                ds.DrawGeometry(line, c, pass == 0 ? 14 : 5, flat);
            }
    }

    /// <summary>转圈：压暗一层 + 白色缺口圆弧，0.9 秒一圈。（已不用，留作对照）</summary>
    private static void RaSpinner(CanvasDrawingSession ds, float cx, float cy, float r)
    {
        ds.FillCircle(cx, cy, r + 14, Color.FromArgb(150, 0, 0, 0));
        float a0 = (float)(Environment.TickCount64 % 900 / 900.0 * Math.PI * 2);
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx + r * MathF.Cos(a0), cy + r * MathF.Sin(a0));
        pb.AddArc(new Vector2(cx, cy), r, r, a0, MathF.PI * 1.5f);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var arc = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(arc, Colors.White, 5, RwRoundStroke);
    }

    private void RaRefreshHome(LibraryItem g)
    {
        _rwHero.Remove(g.Id);
        if (_cs?.Page is { Rw: { Disposed: false } } pg && pg.Tab == 0) RwLoadWallpaper(pg, entry: false);
    }

    // ---------------- 画 ----------------

    /// <summary>标题栏中间：灰色胶囊里 LB · 封面 背景 标志 · RB，当前的那个是白底紫字。</summary>
    private void RaPaintTabs(CanvasDrawingSession ds, RaState a)
    {
        float x = 880, y = 104, h = 74, w = 740;
        ds.FillRoundedRectangle(x, y, w, h, 37, 37, Color.FromArgb(255, 0xE2, 0xE3, 0xE7));
        RaShoulder(ds, x + 20, y + 19, "LB");
        RaShoulder(ds, x + w - 56, y + 19, "RB");
        float cellW = (w - 160) / RaKinds.Length;
        for (int i = 0; i < RaKinds.Length; i++)
        {
            float cx = x + 80 + i * cellW;
            bool on = i == a.Tab;
            if (on) ds.FillRoundedRectangle(cx + 4, y + 8, cellW - 8, h - 16, 29, 29, Color.FromArgb(255, 0xFA, 0xFA, 0xFA));
            using var f = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 34, HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
            ds.DrawText(RaKinds[i].Title, new Windows.Foundation.Rect(cx, y, cellW, h), on ? CpAccentInk : RsSub, f);
        }
    }

    private static void RaShoulder(CanvasDrawingSession ds, float x, float y, string label)
    {
        ds.FillRoundedRectangle(x, y, 36, 36, 9, 9, Ck(Color.FromArgb(255, 0x9A, 0x9C, 0xA3)));
        using var f = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 16, FontWeight = new Windows.UI.Text.FontWeight(700), HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
        ds.DrawText(label, new Windows.Foundation.Rect(x, y, 36, 36), Ck(Color.FromArgb(255, 0xF2, 0xF2, 0xF4)), f);
    }

    private void RaPaint(CanvasDrawingSession ds, RaState a)
    {
        a.NeedTick = false;
        // 12-12 jinyu「loading 动画特别卡」：整页每帧重画要 22 ms（大图高质量缩放、圆角层、文字），只有 30 帧左右。
        // 现在页面有变化时（RsPaint）才把静态部分画进 Cache，动画帧只贴 Cache + 画会动的
        if (!a.InTick || a.Cache == null || a.Cache.Device != ds.Device)
        {
            var sz = _rs?.CustomSurf?.SizeInt32;
            if (sz is { Width: > 0, Height: > 0 } s)
            {
                if (a.Cache == null || a.Cache.Device != ds.Device || a.Cache.SizeInPixels.Width != s.Width || a.Cache.SizeInPixels.Height != s.Height)
                {
                    a.Cache?.Dispose();
                    a.Cache = new CanvasRenderTarget(ds.Device, s.Width, s.Height, 96);
                }
                using var cd = a.Cache.CreateDrawingSession();
                cd.Clear(Colors.Transparent);
                cd.Transform = ds.Transform;
                RaPaintCore(cd, a, 0);
            }
            else { a.Cache?.Dispose(); a.Cache = null; RaPaintCore(ds, a, 0); }
        }
        if (a.Cache != null)
        {
            var xf = ds.Transform;
            ds.Transform = Matrix3x2.Identity;
            ds.DrawImage(a.Cache, 0, 0);
            ds.Transform = xf;
        }
        RaPaintCore(ds, a, 1);
        // 动态预览在播、或者有在转圈的：接着重画（约 12 帧 / 秒）
        // 12-12 jinyu「loading 动画特别卡」：以前每帧 80 ms 定时 + RsPaintSoon 再等 60 ms、整页（标题、胶囊…）重画，只有 7 帧左右；
        // 现在下一拍（约 16 ms）只重画自绘内容层
        if ((a.NeedTick || a.Saving.Count > 0 || a.Busy) && !a.Ticking)
        {
            a.Ticking = true;
            After(1, () => { a.Ticking = false; RaTick(a); });
        }
    }

    private void RaTick(RaState a)
    {
        if (_rs is not { } rs || rs.Stack.Count == 0 || !ReferenceEquals(rs.Stack[^1], a.Page) || a.Page.Paint == null || rs.Stack[^1].Open >= 0) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        using (var ds = Microsoft.Graphics.Canvas.UI.Composition.CanvasComposition.CreateDrawingSession(RsFullSurf(ref rs.CustomSurf, rs.Custom)))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = RsFullXf;
            a.InTick = true;
            try { using (ApHost(rs.Custom, a.Page.Title)) a.Page.Paint(ds); }
            finally { a.InTick = false; }
            a.StatDraw += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        a.StatTicks += t1 - t0; a.StatN++;
        if (a.StatT0 == 0) a.StatT0 = t1;
        double span = (t1 - a.StatT0) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (span >= 3)
        {
            Log.Info($"art page tick: {a.StatN / span:F0} fps, paint {a.StatTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / a.StatN:F1} ms (draw calls {a.StatDraw * 1000.0 / System.Diagnostics.Stopwatch.Frequency / a.StatN:F1} ms)");
            a.StatT0 = t1; a.StatTicks = 0; a.StatN = 0; a.StatDraw = 0;
        }
    }

    /// <summary>pass 0：静态部分（进 Cache）；pass 1：会动的（动图帧、流光），每帧画。</summary>
    private void RaPaintCore(CanvasDrawingSession ds, RaState a, int pass)
    {
        var dev = ds.Device;
        string kind = RaKinds[a.Tab].Kind;
        RaCols = RaColsFor(kind);
        if (pass == 0) {
        // 左栏：来源
        var srcs = RaSources(a);
        for (int i = 0; i < srcs.Count; i++)
        {
            float y = RaTop + i * 140;
            bool sel = i == a.Src;
            bool focus = sel && a.Zone == 0;
            if (sel)
            {
                ds.FillRoundedRectangle(RaLeftX, y, RaLeftW, 128, 36, 36, GfRowSel);   // 12-09：iOS 选中行，平的
                if (focus) RaFocusRect(ds, RaLeftX, y, RaLeftW, 128, 36);
            }
            RaSourceIcon(ds, srcs[i], RaLeftX + 70, y + 64, sel);
            using var f = new CanvasTextFormat { FontFamily = RmFont(srcs[i]), FontSize = 42, FontWeight = new Windows.UI.Text.FontWeight(600), VerticalAlignment = CanvasVerticalAlignment.Center };
            ds.DrawText(srcs[i], new Windows.Foundation.Rect(RaLeftX + 140, y, RaLeftW - 150, 128), sel ? CpAccentInk : RmInk, f);
        }
        // 右栏：灰底卡
        ds.FillRoundedRectangle(RaRightX, RaTop - 10, RaRightW, RaBottom - RaTop + 10, 36, 36, Ck(Color.FromArgb(255, 0xF1, 0xF2, 0xF5)));
        using (var top = CanvasGeometry.CreateRoundedRectangle(dev, RaRightX, RaTop - 10, RaRightW, RaPrevH, 36, 36))
        using (var cut = CanvasGeometry.CreateRectangle(dev, RaRightX, RaTop - 10 + 40, RaRightW, RaPrevH - 40))
        using (var band = top.CombineWith(cut, Matrix3x2.Identity, CanvasGeometryCombine.Union))
        using (var br = new CanvasLinearGradientBrush(dev, Ck(Color.FromArgb(255, 0xEA, 0xEB, 0xEF)), Ck(Color.FromArgb(255, 0xD8, 0xD9, 0xE0))) { StartPoint = new Vector2(0, RaTop), EndPoint = new Vector2(0, RaTop + RaPrevH) })
            ds.FillGeometry(band, br);
        }
        // 现在用着的那张
        if (a.D is { } d && d.Pick.GetValueOrDefault(kind, -1) is var pick and >= 0 && pick < d.Cands[kind].Count)
        {
            var curUrl = d.Cands[kind][pick].Url;
            var frame = kind == "hero" ? RaFrame(a, curUrl ?? (a.CurAnim ? "cur" : null)) : null;
            var bmp = frame ?? AgBitmapOf(d.Cands[kind][pick].Thumb);
            if (bmp != null)
            {
                bool mine = pass == (frame != null ? 1 : 0);
                float maxW = RaRightW - 220, maxH = RaPrevH - 50;
                double k = Math.Min(maxW / bmp.Size.Width, maxH / bmp.Size.Height);
                float iw = (float)(bmp.Size.Width * k), ih = (float)(bmp.Size.Height * k);
                float ix = RaRightX + RaRightW / 2 - iw / 2, iy = RaTop - 10 + RaPrevH / 2 - ih / 2;
                using var rr = CanvasGeometry.CreateRoundedRectangle(dev, ix, iy, iw, ih, kind == "logo" ? 0 : 18, kind == "logo" ? 0 : 18);
                if (mine)
                {
                    if (frame != null) RaFillImage(ds, frame, ix, iy, iw, ih, ix, iy, iw, ih, 18);
                    else using (ds.CreateLayer(1, rr)) ds.DrawImage(bmp, new Windows.Foundation.Rect(ix, iy, iw, ih), bmp.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
                    if (kind == "hero" && (a.CurAnim && d.Cands[kind][pick].Url == null || d.Cands[kind][pick].Url is { } pu && a.Anim.Contains(pu))) RaAnimBadge(ds, ix + 14, iy + 14);
                }
                if (pass == 1 && a.Saving.Contains(kind)) RaFlow(ds, ix - 4, iy - 4, iw + 8, ih + 8, kind == "logo" ? 10 : 22);
                if (pass == 1 && kind == "hero" && a.Saving.Contains("hero")) RaProgress(ds, a, ix, iy, iw, ih);
            }
            else if (pass == 1 && a.Saving.Contains(kind))
            {
                float fw = RaRightW - 220, fh = Math.Min(RaPrevH - 50, fw * 0.32f);
                RaFlow(ds, RaRightX + RaRightW / 2 - fw / 2, RaTop - 10 + RaPrevH / 2 - fh / 2, fw, fh, 22);
            }
        }
        else if (a.D == null)
        {
            // 还在读这款游戏现在用的图：预览位置也跑流光，不写「还没有」
            float fw = kind == "p" ? (RaPrevH - 50) / 1.5f : RaRightW - 220, fh = kind == "p" ? RaPrevH - 50 : Math.Min(RaPrevH - 50, fw * 0.32f);
            float fx0 = RaRightX + RaRightW / 2 - fw / 2, fy0 = RaTop - 10 + RaPrevH / 2 - fh / 2;
            if (pass == 0) ds.FillRoundedRectangle(fx0, fy0, fw, fh, 18, 18, Ck(Color.FromArgb(255, 0xE0, 0xE1, 0xE6)));
            else RaFlow(ds, fx0, fy0, fw, fh, 18);
        }
        else if (pass == 0) RaEmpty(ds, RaRightX + RaRightW / 2, RaTop - 10 + RaPrevH / 2, "还没有" + RaKinds[a.Tab].Title, 0.7f);
        // 候选网格
        var cands = RaCands(a);
        float gx = RaRightX + 36, gy = RaTop - 10 + RaPrevH + 30, gw = RaRightW - 72;
        float cellW = (gw - (RaCols - 1) * 20) / RaCols;
        float aspect = kind switch { "hero" => 0.32f, "logo" => 0.45f, "header" => 0.467f, "icon" => 1f, _ => 1.5f };
        float cellH = cellW * aspect;
        int rowsVisible = Math.Max(1, (int)((RaBottom - 20 - gy) / (cellH + 20)));
        if (cands.Count == 0)
        {
            if (a.Busy)
            {
                // 还在搜：空位占格子，每格一段流光（错开）
                int n = 0;
                for (int row = 0; row < rowsVisible; row++)
                    for (int col = 0; col < RaCols; col++, n++)
                    {
                        float sx = gx + col * (cellW + 20), sy = gy + row * (cellH + 20);
                        if (pass == 0) ds.FillRoundedRectangle(sx, sy, cellW, cellH, 14, 14, Ck(Color.FromArgb(255, 0xEC, 0xED, 0xF1)));
                        else RaFlow(ds, sx, sy, cellW, cellH, 14, n * 0.13f);
                    }
            }
            else if (pass == 0) RaEmpty(ds, RaRightX + RaRightW / 2, (gy + RaBottom) / 2, a.Status, 1);
            return;
        }
        int focusRow = a.Idx / RaCols;
        if (focusRow < a.Scroll) a.Scroll = focusRow;
        if (focusRow >= a.Scroll + rowsVisible) a.Scroll = focusRow - rowsVisible + 1;
        using var clip = CanvasGeometry.CreateRectangle(dev, RaRightX, gy - 12, RaRightW, RaBottom - gy + 8);
        using (ds.CreateLayer(1, clip))
            for (int i = a.Scroll * RaCols; i < cands.Count && i < (a.Scroll + rowsVisible) * RaCols; i++)
            {
                float x = gx + i % RaCols * (cellW + 20), y = gy + (i / RaCols - a.Scroll) * (cellH + 20);
                var frame = RaFrame(a, cands[i].Url is { } fu && a.Anim.Contains(fu) ? fu : null);
                bool mine = pass == (frame != null ? 1 : 0);
                if (pass == 0 && a.Zone == 1 && i == a.Idx) RaFocusRect(ds, x, y, cellW, cellH, 14);
                if (!mine) { if (pass == 0) ds.FillRoundedRectangle(x, y, cellW, cellH, 14, 14, Ck(Color.FromArgb(255, 0xE0, 0xE1, 0xE6))); continue; }
                var bmp = frame ?? AgBitmapOf(cands[i].Thumb);
                using var rr = CanvasGeometry.CreateRoundedRectangle(dev, x, y, cellW, cellH, 14, 14);
                if (frame == null) ds.FillGeometry(rr, Ck(Color.FromArgb(255, 0xE0, 0xE1, 0xE6)));
                if (bmp != null)
                {
                    double k = kind == "logo" ? Math.Min(cellW / bmp.Size.Width, cellH / bmp.Size.Height) : Math.Max(cellW / bmp.Size.Width, cellH / bmp.Size.Height);
                    float iw = (float)(bmp.Size.Width * k), ih = (float)(bmp.Size.Height * k);
                    // 动图帧每帧都画：用图片画刷填圆角矩形，不开圆角层（层每个都要一张离屏图，7 个就很慢）
                    if (frame != null) RaFillImage(ds, frame, x, y, cellW, cellH, x + cellW / 2 - iw / 2, y + cellH / 2 - ih / 2, iw, ih, 14);
                    else using (ds.CreateLayer(1, rr)) ds.DrawImage(bmp, new Windows.Foundation.Rect(x + cellW / 2 - iw / 2, y + cellH / 2 - ih / 2, iw, ih), bmp.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
                }
                if (a.D is { } dd && (RaIsCurrent(dd, kind, cands[i].Url) || kind == "hero" && a.CurAnimSrc != null && cands[i].Url == a.CurAnimSrc && RaIsCurrent(dd, kind, null, nullOk: true))) RaCheck(ds, x + cellW - 26, y + 26);
                if (cands[i].Url is { } au && a.Anim.Contains(au)) RaAnimBadge(ds, x + 10, y + 10);
                // 不是 Steam 标准尺寸的图：左下角一个黄色「尺寸不符」
                if (a.D is { } d2 && cands[i].Url is { } cu && d2.Sizes.TryGetValue(cu, out var sz) && sz.Split('×') is [var sw, var sh]
                    && int.TryParse(sw.Trim(), out var iw0) && int.TryParse(sh.Trim(), out var ih0) && !LocalScrape.IsSteamSize(kind, iw0, ih0))
                    CaChipLeft(ds, "尺寸不符", x + 8, y + cellH - 28, 2);
            }
    }

    private static bool RaIsCurrent(AgDraft d, string kind, string? url, bool nullOk = false)
    {
        int pick = d.Pick.GetValueOrDefault(kind, -1);
        return pick >= 0 && pick < d.Cands[kind].Count && d.Cands[kind][pick].Url == url && (url != null || nullOk);
    }

    /// <summary>动图候选角上的标记：半透明黑胶囊里一个 ▶ +「动图」。</summary>
    private static void RaAnimBadge(CanvasDrawingSession ds, float x, float y)
    {
        ds.FillRoundedRectangle(x, y, 76, 32, 16, 16, Color.FromArgb(160, 0, 0, 0));
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(x + 14, y + 9); pb.AddLine(x + 26, y + 16); pb.AddLine(x + 14, y + 23); pb.EndFigure(CanvasFigureLoop.Closed);
        using var tri = CanvasGeometry.CreatePath(pb);
        ds.FillGeometry(tri, Colors.White);
        if (_raBadgeText == null || _raBadgeText.Device != ds.Device)
        {
            _raBadgeText?.Dispose();
            using var f = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 19, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
            _raBadgeText = new CanvasTextLayout(ds.Device, "动图", f, 46, 32);
        }
        ds.DrawTextLayout(_raBadgeText, x + 31, y - 1, Colors.White);
    }

    private static CanvasTextLayout? _raBadgeText;

    /// <summary>图片按 (dx, dy, dw, dh) 摆放、只露出圆角框 (x, y, w, h) 里的部分。</summary>
    private static void RaFillImage(CanvasDrawingSession ds, CanvasBitmap bmp, float x, float y, float w, float h, float dx, float dy, float dw, float dh, float r)
    {
        using var br = new Microsoft.Graphics.Canvas.Brushes.CanvasImageBrush(ds.Device, bmp) { Interpolation = CanvasImageInterpolation.Linear };
        br.Transform = Matrix3x2.CreateScale(dw / (float)bmp.Size.Width, dh / (float)bmp.Size.Height) * Matrix3x2.CreateTranslation(dx, dy);
        ds.FillRoundedRectangle(x, y, w, h, r, r, br);
    }

    /// <summary>
    /// 自绘页的焦点：这里只登记位置（设计坐标，和内容同一套），由浮窗自己的焦点框（流光 + 弹簧移动，和首页一样）套上去。
    /// 12-08 以前是在内容里画一个静态括号，换焦点就是一跳。
    /// </summary>
    private static (float X, float Y, float W, float H, float R)? _raPaintFocus;
    private static void RaFocusRect(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
        => _raPaintFocus = (x, y, w, h, Math.Clamp(r, 0f, MathF.Min(w, h) / 2f));

    private static void RaCheck(CanvasDrawingSession ds, float cx, float cy)
    {
        ds.FillCircle(cx, cy, 18, Color.FromArgb(255, 0xFA, 0xFA, 0xFA));
        ds.FillCircle(cx, cy, 15, Color.FromArgb(255, 0x2B, 0xC7, 0x8A));
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx - 7, cy); pb.AddLine(cx - 2, cy + 5); pb.AddLine(cx + 7, cy - 5); pb.EndFigure(CanvasFigureLoop.Open);
        using var tick = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(tick, Color.FromArgb(255, 0xFA, 0xFA, 0xFA), 4, RwRoundStroke);
    }

    /// <summary>空状态：灰色图片图标 + 一行说明（Cocoon 的「Select a source and press A to scrape」）。</summary>
    private static void RaEmpty(CanvasDrawingSession ds, float cx, float cy, string text, float k)
    {
        float s = 112 * k;
        ds.FillRoundedRectangle(cx - s / 2, cy - s / 2 - 50 * k, s, s, 14 * k, 14 * k, Ck(Color.FromArgb(255, 0x8E, 0x90, 0x98)));
        using (var pb = new CanvasPathBuilder(ds.Device))
        {
            float bx = cx - s / 2, by = cy - s / 2 - 50 * k;
            pb.BeginFigure(bx + s * 0.14f, by + s * 0.84f); pb.AddLine(bx + s * 0.40f, by + s * 0.52f); pb.AddLine(bx + s * 0.56f, by + s * 0.70f);
            pb.AddLine(bx + s * 0.68f, by + s * 0.58f); pb.AddLine(bx + s * 0.86f, by + s * 0.84f); pb.EndFigure(CanvasFigureLoop.Closed);
            using var mtn = CanvasGeometry.CreatePath(pb);
            ds.FillGeometry(mtn, Ck(Color.FromArgb(255, 0xF7, 0xF8, 0xFA)));
        }
        using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 34 * k, HorizontalAlignment = CanvasHorizontalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
        ds.DrawText(text, new Windows.Foundation.Rect(cx - 600, cy + s / 2 - 10 * k, 1200, 60), RsSub, f);
    }

    private void RaSourceIcon(CanvasDrawingSession ds, string src, float cx, float cy, bool sel)
    {
        var ink = sel ? CpAccentInk : RmInk;
        if (src == "SteamGridDB")
        {
            for (int k = 2; k >= 0; k--)
            {
                float o = k * 6;
                ds.FillRoundedRectangle(cx - 30 + o, cy - 22 + o, 52, 34, 8, 8, Ck(Color.FromArgb(255, 0xFA, 0xFA, 0xFA)));
                ds.DrawRoundedRectangle(cx - 30 + o, cy - 22 + o, 52, 34, 8, 8, k == 0 && sel ? ink : Ck(Color.FromArgb(255, 0x9A, 0x9C, 0xA3)), 3);
            }
            if (sel) ds.FillRoundedRectangle(cx - 30, cy - 22, 52, 34, 8, 8, ink);
            return;
        }
        if (src == "Steam 官方")
        {
            ds.FillCircle(cx, cy, 30, ink);
            _rwSteamSvg ??= Microsoft.Graphics.Canvas.Svg.CanvasSvgDocument.LoadFromXml(ds.Device, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "Steam.svg")));
            _rwSteamSvg.Root.SetColorAttribute("fill", sel ? Color.FromArgb(255, 0xFA, 0xFA, 0xFA) : Ck(Color.FromArgb(255, 0xFA, 0xFA, 0xFA)));
            ds.DrawSvg(_rwSteamSvg, new Windows.Foundation.Size(40, 40), cx - 20, cy - 20);
            return;
        }
        // 本地图片：上传箭头 + 托盘
        ds.FillRoundedRectangle(cx - 30, cy + 2, 60, 28, 8, 8, ink);
        ds.FillRectangle(cx - 6, cy - 22, 12, 34, ink);
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx - 20, cy - 14); pb.AddLine(cx, cy - 34); pb.AddLine(cx + 20, cy - 14); pb.EndFigure(CanvasFigureLoop.Closed);
        using var head = CanvasGeometry.CreatePath(pb);
        ds.FillGeometry(head, ink);
        ds.FillRectangle(cx - 6, cy + 2, 12, 10, sel ? GfRowSel : Ck(Color.FromArgb(255, 0xF2, 0xF2, 0xF7)));
    }

    // ---------------- 候选 ----------------

    private List<(string? Url, string Thumb)> RaCands(RaState a)
    {
        if (a.D is not { } d) return new();
        string kind = RaKinds[a.Tab].Kind;
        string src = RaSources(a)[Math.Clamp(a.Src, 0, RaSources(a).Count - 1)];
        switch (src)
        {
            case "Steam 官方":
                return d.Official.TryGetValue(kind, out var o) ? new() { (o.Url, o.Thumb) } : new();
            case "本地图片":
                return (a.Local ?? new()).Select(p => ((string?)("file:" + p), p)).ToList();
            default:
                return a.Searched.Contains(kind) ? d.Cands[kind].Where(c => c.Url != null).ToList() : new();
        }
    }

    /// <summary>本地图片：图片、视频（封面图常放这里）、下载、桌面四个文件夹第一层的图，按修改时间新的在前，最多 80 张。</summary>
    private static List<string> RaLocalImages()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp" };
        var files = new List<FileInfo>();
        foreach (var dir in dirs.Where(Directory.Exists))
            try { files.AddRange(new DirectoryInfo(dir).EnumerateFiles().Where(f => exts.Contains(f.Extension))); } catch { }
        return files.OrderByDescending(f => f.LastWriteTimeUtc).Take(80).Select(f => f.FullName).ToList();
    }

    // ---------------- 输入 ----------------

    private bool RaMove(RaState a, Direction dir)
    {
        RaCols = RaColsFor(RaKinds[a.Tab].Kind);
        var srcs = RaSources(a);
        if (a.Zone == 0)
        {
            if (dir == Direction.Up && a.Src > 0) { a.Src--; a.Idx = 0; a.Scroll = 0; return true; }
            if (dir == Direction.Down && a.Src < srcs.Count - 1) { a.Src++; a.Idx = 0; a.Scroll = 0; return true; }
            if (dir == Direction.Right && RaCands(a).Count > 0) { a.Zone = 1; return true; }
            return false;
        }
        int n = RaCands(a).Count;
        int j = a.Idx;
        if (dir == Direction.Left) { if (a.Idx % RaCols == 0) { a.Zone = 0; return true; } j--; }
        else if (dir == Direction.Right) j = a.Idx % RaCols == RaCols - 1 ? a.Idx : a.Idx + 1;
        else if (dir == Direction.Up) j -= RaCols;
        else j += RaCols;
        if (j < 0 || j >= n || j == a.Idx) return false;
        a.Idx = j;
        return true;
    }

    private void RaActivate(RaState a, LibraryItem g)
    {
        if (a.D is not { } d) { Cue(Sfx.Bump); return; }
        string kind = RaKinds[a.Tab].Kind;
        if (a.Zone == 0)
        {
            string src = RaSources(a)[Math.Clamp(a.Src, 0, RaSources(a).Count - 1)];
            Cue(Sfx.Activate);
            if (src == "本地图片")
            {
                a.Local ??= RaLocalImages();
                a.Status = a.Local.Count == 0 ? "图片、视频、下载、桌面里没有图片" : "";
                if (a.Local.Count > 0) { a.Zone = 1; a.Idx = 0; }
                return;
            }
            if (src == "Steam 官方") { if (RaCands(a).Count > 0) { a.Zone = 1; a.Idx = 0; } return; }
            if (!a.Searched.Contains(kind) || d.Cands[kind].All(c => c.Url == null)) _ = RaSearch(a, g);
            else { a.Zone = 1; a.Idx = 0; }
            return;
        }
        // 网格：换成这张（还没保存，Y ✓ 才存）
        var cands = RaCands(a);
        if (a.Idx >= cands.Count) return;
        var c = cands[a.Idx];
        var list = d.Cands[kind];
        int at = list.FindIndex(x => x.Url == c.Url);
        if (at < 0) { list.Add(c); at = list.Count - 1; }
        d.Pick[kind] = at;
        Cue(Sfx.Positive);
        if (at != a.Orig.GetValueOrDefault(kind, -1)) { a.Orig[kind] = at; RaSaveKind(a, d, g, kind); }
    }

    /// <summary>SteamGridDB：按游戏名搜，取第一款的候选（三种图一起取），取好留在网格里。</summary>
    private async Task RaSearch(RaState a, LibraryItem g, bool auto = false)
    {
        if (a.D is not { } d || a.Busy) return;
        a.Busy = true;
        a.Status = "正在获取…";
        RsPaintSoon();
        try
        {
            // 识别时记着 SteamGridDB 编号：直接用，不再按名字搜
            if (d.Matches.Count == 0 && d.Match < 0 && RwMetaOf(g).TryGetValue(LocalScrape.IdKey("sgdb"), out var sgId))
            {
                d.Matches.Add(new JsonObject { ["source"] = "sgdb", ["id"] = sgId, ["name"] = g.Title });
                d.Match = 0;
            }
            // 12-12：Steam 游戏按 appid 对到 SteamGridDB 那一款（和首页自动挑动图同一个）——按名字搜会对错，比如 COD 搜到 2003 年那款
            if (d.Matches.Count == 0 && d.Match < 0 && g.Platform == "steam")
            {
                string? sgSteam = null;
                try { sgSteam = await AnimatedCovers.SgdbIdForSteam(g.Id); } catch (Exception ex) { Log.Warn($"art page sgdb for steam {g.Id}: {ex.Message}"); }
                if (sgSteam != null)
                {
                    d.Matches.Add(new JsonObject { ["source"] = "sgdb", ["id"] = sgSteam, ["name"] = g.Title, ["steamAppId"] = g.Id });
                    d.Match = 0;
                    Log.Info($"art page {g.Id}: steamgriddb game {sgSteam}");
                }
            }
            if (d.Matches.Count == 0 && d.Match < 0)
            {
                d.Query = g.Title;
                await AgSearch(d);
            }
            var match = d.Match >= 0 && d.Match < d.Matches.Count ? d.Matches[d.Match] : d.Matches.FirstOrDefault();
            if (match == null) a.Status = "SteamGridDB 上没找到这款游戏";
            else
            {
                d.Match = d.Matches.IndexOf(match);
                if (Str(match["source"]) == "sgdb") d.Sgdb = Str(match["id"]);
                d.SteamAppId ??= Str(match["steamAppId"]);
                var keepPick = d.Pick.ToDictionary(kv => kv.Key, kv => kv.Value);
                // 12-12：背景的动图候选（和自动挑动态背景同一套筛选），和静态候选一起取
                var animTask = AnimatedCovers.AnimatedHeroesAsync(d.Sgdb, d.SteamAppId ?? (g.Platform == "steam" ? g.Id : null));
                await AgLoadCandidates(d, match);
                // 取候选会把每种默认选成第一张：改回原来选着的（还没按 A 换）
                foreach (var kv in keepPick) d.Pick[kv.Key] = kv.Value;
                if (d.SteamAppId != null) await AgLoadOfficial(d);
                var hl = d.Cands["hero"];
                int at = hl.Count(c => c.Url == null);
                foreach (var (u, t, w, h) in await animTask)
                {
                    if (hl.Any(c => c.Url == u)) continue;
                    hl.Insert(at++, (u, ""));
                    a.Anim.Add(u);
                    // 预览是 webm 小视频：后台截一帧当静态图，再抽一串帧直接播（12-12 jinyu：动图要直接看到动态的预览）
                    _ = Task.Run(async () =>
                    {
                        var still = await AnimatedCovers.ThumbStillAsync(t) ?? u;
                        _dq.TryEnqueue(() => { int k = hl.FindIndex(c => c.Url == u); if (k >= 0) hl[k] = (u, still); RsPaintSoon(); });
                    });
                    a.FrameSrc[u] = t;
                    if (w > 0 && h > 0) d.Sizes[u] = $"{w} × {h}";
                }
                foreach (var (kind, _) in RaKinds) a.Searched.Add(kind);
                a.Status = "没有候选图";
                if (!auto && RaCands(a).Count > 0) { a.Zone = 1; a.Idx = 0; }
            }
        }
        catch (Exception ex) { Log.Warn($"art page search: {ex.Message}"); a.Status = "连不上 SteamGridDB"; }
        a.Busy = false;
        RsPaintSoon();
    }
}
