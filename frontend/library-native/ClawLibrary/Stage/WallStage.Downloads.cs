// 下载页（12-16 jinyu 确认的设计稿：claude.ai/artifact/Lq8RmmAE3ssnMAHLQKShNE）。
// 首页 / 游戏库顶栏右边的下载圆钮按 A 打开，和搜索、成就同一张二级大面板，一整页往下滚：
//   正在下载：整宽大卡，上面是这款游戏的横幅（原比例不裁），横幅下半压着实时网速曲线、游戏名、状态、大百分比；
//     下面进度条、已下载 / 总大小 · 网速 · 峰值 · 磁盘写入，右边「暂停 / 继续」。没有在下载时缩成一张小卡 +「浏览未安装的游戏」。
//   队列 / 可更新（右上「全部更新」）/ 已完成（按天分组，右上「清除」）：一行一款，左边 Steam 同款横版封面（460×215）。
//   哪段空了只换成一行灰字。右上角是各个库目录所在盘的剩余空间。下载设置不放这页（12-16 jinyu：放进软件设置）。
// 数据全部来自 Steam 自己的界面接口（Data/SteamDownloads），每秒读一次，全程不打开 Steam 窗口。
// 手柄：↑↓ 在可以按的东西之间走（页面跟着滚），A 按；触屏：点、上下拖。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Rect = Windows.Foundation.Rect;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class DlTarget
    {
        public required string Key;
        public float X, Y, W, H, R;
        public Action? Act;
    }

    private sealed class DlRowM
    {
        public uint AppId;
        public string Name = "", Sub = "";
        public bool Warn;
        public string? Pill;
        public bool Primary;
        public Action? Act;
    }

    private sealed class DlState
    {
        public SteamDownloads.Snapshot? Snap;
        public List<SteamDownloads.Folder> Folders = new();
        public bool Loaded, SteamDown;
        public long FoldersAt;
        public float Scroll;
        public bool Manual;
        public string? SelKey;
        public List<DlTarget> Targets = new();
        /// <summary>焦点在左列（0）还是右列（1）；Nav = 左列选中的那项。</summary>
        public int Zone, Nav;
    }

    private DlState? _dl;
    // 整屏页（12-16 jinyu：照全局页面规范）：右列和系统 / 相册页同位置 x 636、宽 1240，从 150 排到屏幕底
    private const float DlX = 636, DlW = 1240, DlTop = 150, DlBottom = 1186;
    private const float DlArtW = 240, DlArtH = 112, DlRowH = 144, DlEmptyH = 120;
    private static float DlCardR => ApCardR;
    private static readonly HashSet<uint> DlBusy = new();

    // ---------------- 打开 / 轮询 ----------------

    private void DlOpen(CsPage p)
    {
        var s = new DlState();
        _dl = s;
        Cue(Sfx.ModalShow);
        RsOpen(new LibraryItem { Id = "__downloads", Title = "下载", Kind = ItemKind.Game }, p, DlPage(s));
        _ = DlLoop(s);
    }

    private RsPage DlPage(DlState s) => new()
    {
        Title = "下载",
        NoY = true,
        Full = true,
        Build = () => new(),
        Paint = ds => DlPaint(ds, s),
        BackHook = () => { if (s.Zone != 1) return false; s.Zone = 0; return true; },
        Move = dir => DlMove(s, dir),
        Activate = () => DlActivate(s),
        Click = (x, y) => DlClick(s, x, y),
        Drag = dy => DlDrag(s, dy),
        FocusRect = () => DlFocus(s),
    };

    private bool DlIsOpen(DlState s) => _dl == s && _rs is { } rs && rs.Stack.Any(p => p.Title == "下载");

    private async Task DlLoop(DlState s)
    {
        bool first = true;
        while (DlIsOpen(s))
        {
            var snap = await SteamDownloads.Poll();
            if (!DlIsOpen(s)) break;
            s.SteamDown = snap == null;
            if (snap != null) s.Snap = snap;
            if (Environment.TickCount64 - s.FoldersAt > 15000 && !s.SteamDown)
            {
                s.FoldersAt = Environment.TickCount64;
                s.Folders = await SteamDownloads.Folders();
            }
            // 第一次读快照时 Steam 的回调才刚挂上，数据要下一拍才有：隔 300 ms 再读一次就画
            if (first && snap is { Ov: null }) { first = false; await Task.Delay(300); continue; }
            first = false;
            s.Loaded = true;
            RsPaintSoon();
            await Task.Delay(1000);
        }
    }

    // ---------------- 模型 ----------------

    private LibraryItem? DlGame(uint id) => _lib.ById.TryGetValue(id.ToString(), out var g) && g.Platform == "steam" ? g : null;

    private string DlName(uint id, string steamName) => DlGame(id)?.Title is { Length: > 0 } t ? t : steamName.Length > 0 ? steamName : $"App {id}";

    private static string DlSize(long b)
    {
        double v = b;
        if (v >= 1L << 30) return $"{v / (1L << 30):0.0} GB";
        if (v >= 1L << 20) return $"{v / (1L << 20):0.0} MB";
        return $"{Math.Max(0, v / 1024):0} KB";
    }

    private static string DlSpeed(long bps) => bps >= 1L << 20 ? $"{bps / (double)(1L << 20):0.0} MB/s" : $"{bps / 1024.0:0} KB/s";

    private static string DlEta(int sec)
    {
        if (sec < 0) return "";
        if (sec < 60) return "剩余不到 1 分钟";
        int m = (sec + 59) / 60;
        return m < 60 ? $"剩余 {m} 分钟" : m % 60 == 0 ? $"剩余 {m / 60} 小时" : $"剩余 {m / 60} 小时 {m % 60} 分钟";
    }

    private static string DlDay(long unix)
    {
        if (unix <= 0) return "更早";
        var d = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().Date;
        var today = DateTime.Today;
        return d == today ? "今天" : d == today.AddDays(-1) ? "昨天" : d.Year == today.Year ? $"{d.Month}月{d.Day}日" : $"{d.Year}年{d.Month}月{d.Day}日";
    }

    private static string DlClock(long unix) => unix <= 0 ? "" : DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("HH:mm");

    /// <summary>横版封面（Steam 的 header，460×215）：本机 Steam 缓存里有就用，没有用 Steam 商店的图（下载后缓存）。</summary>
    private readonly Dictionary<uint, string> _dlHeader = new();
    private string DlHeaderArt(uint id)
    {
        if (_dlHeader.TryGetValue(id, out var p)) return p;
        string? hit = null;
        try
        {
            if (_steamRoot != null && Path.Combine(_steamRoot, "appcache", "librarycache", id.ToString()) is var dir && Directory.Exists(dir))
            {
                var files = Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories);
                hit = files.FirstOrDefault(f => Path.GetFileName(f).Equals("header_schinese.jpg", StringComparison.OrdinalIgnoreCase))
                   ?? files.FirstOrDefault(f => Path.GetFileName(f).Equals("header.jpg", StringComparison.OrdinalIgnoreCase))
                   ?? files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("library_header", StringComparison.OrdinalIgnoreCase) && !f.Contains("blur", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (Exception) { }
        p = hit ?? $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/header.jpg";
        _dlHeader[id] = p;
        return p;
    }

    /// <summary>大卡的横幅：游戏库里的横幅图（和首页同一张），没有就用 Steam 商店的 library_hero。</summary>
    private string DlHeroArt(uint id)
    {
        if (DlGame(id) is { Art: { } kit } && kit.Has('g')) return kit.File('g');
        if (_steamRoot != null && Steam.ArtSources(_steamRoot, _steamUser, id.ToString()).Hero is { } h && File.Exists(h)) return h;
        return $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/library_hero.jpg";
    }

    /// <summary>正在下载的是哪一款：Steam 概览里的那款；全部暂停时概览是空的，用队列第一款。</summary>
    private static (uint Id, SteamDownloads.Item? Item) DlCurrent(SteamDownloads.Snapshot snap)
    {
        uint id = snap.Ov?.AppId ?? 0;
        if (id == 0) id = snap.Items.FirstOrDefault(i => i.Active)?.AppId ?? 0;
        if (id == 0 && snap.Ov is { Paused: true }) id = snap.Items.Where(i => !i.Completed && i.Queue >= 0).OrderBy(i => i.Queue).FirstOrDefault()?.AppId ?? 0;
        return (id, snap.Items.FirstOrDefault(i => i.AppId == id));
    }

    private async Task DlDo(uint id, Func<Task<bool>> act, string fail)
    {
        if (!DlBusy.Add(id)) return;
        try { if (!await act()) { Cue(Sfx.Error); Toast(fail); } }
        finally { DlBusy.Remove(id); }
        if (_dl is { } s) { s.Snap = await SteamDownloads.Poll() ?? s.Snap; RsPaintSoon(); }
    }

    // ---------------- 画 ----------------

    // 左列（和系统 / 相册页同一套：x 44、宽 562、每项 124 高，选中 = 卡片 + 主题色字）
    private const float DlNavX = 44, DlNavW = 562, DlNavTop = 150, DlNavSlot = 124;
    private static readonly string[] DlNavNames = { "全部", "正在下载", "队列", "可更新", "已完成" };
    private const int DlNavAll = 0, DlNavCur = 1, DlNavQueue = 2, DlNavUpd = 3, DlNavDone = 4;

    private (float X, float Y, float W, float H, float R) DlNavRect(int i) => (DlNavX, DlNavTop + i * DlNavSlot + 4, DlNavW, DlNavSlot - 8, ApCardR);

    private void DlPaintLeft(CanvasDrawingSession ds, DlState s, int[] counts)
    {
        for (int i = 0; i < DlNavNames.Length; i++)
        {
            float y = DlNavTop + i * DlNavSlot, cy = y + DlNavSlot / 2;
            bool on = i == s.Nav;
            if (on) CpCard(ds, DlNavX, y + 4, DlNavW, DlNavSlot - 8, null, ApCardR);
            var ink = on ? CpAccentInk : RmInk;
            DlNavIcon(ds, i, DlNavX + 66, cy, ink);
            using (var f = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 36, FontWeight = CpTitleWt, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(DlNavNames[i], new Rect(DlNavX + 126, y, DlNavW - 236, DlNavSlot), ink, f);
            if (counts[i] >= 0)
                using (var nf = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 30, FontWeight = new Windows.UI.Text.FontWeight(500), HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
                    ds.DrawText(counts[i].ToString(), new Rect(DlNavX + DlNavW - 136, y, 100, DlNavSlot), on ? Color.FromArgb(190, CpAccentInk.R, CpAccentInk.G, CpAccentInk.B) : Ck(Color.FromArgb(255, 0x8E, 0x90, 0x98)), nf);
        }
        // 左下：各个 Steam 库所在盘的空间（系统页左下是电池表，这里是磁盘）
        var drives = s.Folders.GroupBy(f => f.Drive).Select(g => g.First()).Take(3).ToList();
        if (drives.Count == 0) return;
        float cardY = DlNavTop + DlNavNames.Length * DlNavSlot + 30, cardH = 1186 - cardY;
        CpCard(ds, DlNavX, cardY, DlNavW, cardH, null, ApCardR);
        float rowH = MathF.Min(150, (cardH - 40) / drives.Count), y0 = cardY + (cardH - rowH * drives.Count) / 2;
        for (int k = 0; k < drives.Count; k++)
        {
            var f = drives[k];
            float y = y0 + k * rowH, x = DlNavX + 40, w = DlNavW - 80;
            using (var fl = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 40, FontWeight = new Windows.UI.Text.FontWeight(700), WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(f.Drive, new Rect(x, y + 14, 120, 56), RmInk, fl);
            string free = $"{DlSize(f.Free)} 可用";
            using (var fr = new CanvasTextFormat { FontFamily = RmFont(free), FontSize = 30, HorizontalAlignment = CanvasHorizontalAlignment.Right, WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(free, new Rect(x + 100, y + 22, w - 100, 44), RsSub, fr);
            float by = y + 88;
            DkWellOr(ds, x, by, w, 14);
            if (f.Capacity > 0)
            {
                float used = w * Math.Clamp(1 - f.Free / (float)f.Capacity, 0, 1);
                if (f.Free < 20L << 30) ds.FillRoundedRectangle(x, by, MathF.Max(14, used), 14, 7, 7, Color.FromArgb(255, 0xF0, 0x8A, 0x24));
                else using (var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(x, 0), EndPoint = new Vector2(x + w, 0) })
                    ds.FillRoundedRectangle(x, by, MathF.Max(14, used), 14, 7, 7, br);
            }
        }
    }

    private void DkWellOr(CanvasDrawingSession ds, float x, float y, float w, float h)
    {
        if (CocoonPalette.Dark) DkWell(ds, x, y, w, h, h / 2);
        else ds.FillRoundedRectangle(x, y, w, h, h / 2, h / 2, GfFill);
    }

    private void DlNavIcon(CanvasDrawingSession ds, int i, float cx, float cy, Color ink)
    {
        switch (i)
        {
            case DlNavAll:
                for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++)
                    ds.FillRoundedRectangle(cx - 22 + a * 24, cy - 22 + b * 24, 20, 20, 6, 6, ink);
                break;
            case DlNavCur:
                DlIconDownload(ds, cx, cy - 2, ink, 1.25f);
                break;
            case DlNavQueue:
                foreach (var (dy, w) in new[] { (-14f, 44f), (0f, 44f), (14f, 28f) })
                    ds.DrawLine(cx - 22, cy + dy, cx - 22 + w, cy + dy, ink, 4.5f, RwRoundStroke);
                break;
            case DlNavUpd:
            {
                ds.DrawCircle(cx, cy, 22, ink, 4);
                using var pb = new CanvasPathBuilder(ds.Device);
                pb.BeginFigure(cx, cy + 11); pb.AddLine(cx, cy - 10); pb.EndFigure(CanvasFigureLoop.Open);
                pb.BeginFigure(cx - 9, cy - 1); pb.AddLine(cx, cy - 10); pb.AddLine(cx + 9, cy - 1); pb.EndFigure(CanvasFigureLoop.Open);
                using var g = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(g, ink, 4, RwRoundStroke);
                break;
            }
            default:
            {
                ds.DrawCircle(cx, cy, 22, ink, 4);
                using var pb = new CanvasPathBuilder(ds.Device);
                pb.BeginFigure(cx - 10, cy + 1); pb.AddLine(cx - 3, cy + 8); pb.AddLine(cx + 11, cy - 7); pb.EndFigure(CanvasFigureLoop.Open);
                using var g = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(g, ink, 4, RwRoundStroke);
                break;
            }
        }
    }

    private void DlPaint(CanvasDrawingSession ds, DlState s)
    {
        s.Targets.Clear();
        if (!s.Loaded) return;
        var snap = s.Snap ?? new SteamDownloads.Snapshot();
        var dev = ds.Device;

        var (curId, curItem) = s.SteamDown ? (0u, null) : DlCurrent(snap);
        var queue = snap.Items.Where(i => !i.Completed && i.Queue >= 0 && i.AppId != curId).OrderBy(i => i.Queue).ToList();
        var updates = snap.Items.Where(i => !i.Completed && i.Queue < 0 && i.AppId != curId).ToList();
        // 已完成：我们记下的 + Steam 列表里没有完成时间的（Steam 自己也不写时间）
        var recs = SteamDownloads.Records().OrderByDescending(r => r.Time).ToList();
        var recIds = recs.Select(r => r.AppId).ToHashSet();
        var steamDone = snap.Items.Where(i => i.Completed).ToList();
        foreach (var i in steamDone.Where(i => i.CompletedTime <= 0 && !recIds.Contains(i.AppId)))
            recs.Add(new SteamDownloads.Record { AppId = i.AppId, Name = i.Name, Kind = i.Install ? "install" : "update", Bytes = i.Total, Time = 0 });

        DlPaintLeft(ds, s, new[] { -1, curId != 0 ? 1 : 0, queue.Count, updates.Count, recs.Count });

        // 右列排版（内容坐标：从 DlTop 往下，画的时候减去滚动）
        var blocks = new List<(float Y, float H, Action<float> Draw)>();
        float y = DlTop;
        bool all = s.Nav == DlNavAll;

        if (all || s.Nav == DlNavCur)
        {
            if (curId != 0)
            {
                var ov = snap.Ov is { } o && o.AppId == curId ? o : null;
                float bannerH = DlW * 620f / 1920f, h = bannerH + 150;
                float yy = y;
                bool paused = ov == null || ov.Paused || curItem is { Paused: true };
                s.Targets.Add(new DlTarget
                {
                    Key = "hero", X = DlX + DlW - 44 - 200, Y = yy + bannerH + 39, W = 200, H = 72, R = 36,
                    Act = () => _ = DlDo(curId, () => paused ? (curItem is { Paused: true } ? SteamDownloads.Resume(curId) : SteamDownloads.ResumeAll()) : SteamDownloads.PauseAll(), "Steam 没有响应"),
                });
                blocks.Add((y, h, oy => DlPaintHero(ds, oy, bannerH, curId, curItem, ov, paused)));
                y += h + 40;
            }
            else
            {
                float yy = y;
                s.Targets.Add(new DlTarget
                {
                    Key = "idle", X = DlX + DlW / 2 - 190, Y = yy + 216, W = 380, H = 72, R = 36,
                    Act = s.SteamDown ? DlStartSteam : DlBrowseUninstalled,
                });
                blocks.Add((y, 330, oy => DlPaintIdle(ds, oy, s.SteamDown)));
                y += 330 + 40;
            }
        }

        if (all || s.Nav == DlNavQueue)
        {
            y = DlSection(ds, s, blocks, y, all ? "队列" : null, null, null);
            y = DlRows(ds, s, blocks, y, "q", queue.Select(i => new DlRowM
            {
                AppId = i.AppId, Name = DlName(i.AppId, i.Name),
                Sub = i.Total > 0 ? $"排队中 · {DlSize(i.Total)}" : "排队中",
                Pill = "立即下载", Act = () => _ = DlDo(i.AppId, () => SteamDownloads.MoveToFront(i.AppId), "Steam 没有响应"),
            }).ToList(), "队列里没有游戏", DlIconQueue);
        }

        if (all || s.Nav == DlNavUpd)
        {
            long updTotal = updates.Sum(i => Math.Max(0, i.Total - i.Done));
            y = DlSection(ds, s, blocks, y, all ? "可更新" : null, updates.Count > 1 ? (updTotal > 0 ? $"全部更新 · {DlSize(updTotal)}" : "全部更新") : null,
                () => _ = DlUpdateAll(updates.Select(i => (i.AppId, i.Paused)).ToList()));
            y = DlRows(ds, s, blocks, y, "u", updates.Select(i => new DlRowM
            {
                AppId = i.AppId, Name = DlName(i.AppId, i.Name),
                Sub = i.Error != null ? "更新失败" : string.Join(" · ", new[]
                {
                    i.Total > 0 ? DlSize(Math.Max(0, i.Total - i.Done)) : null,
                    i.Paused ? "已暂停" : i.Deferred > 0 ? $"计划在 {DlDay(i.Deferred)} {DlClock(i.Deferred)}" : null,
                }.Where(t => t != null)),
                Warn = i.Error != null,
                Pill = i.Paused ? "继续" : "更新", Primary = true,
                Act = () => _ = DlDo(i.AppId, () => i.Paused ? SteamDownloads.Resume(i.AppId) : SteamDownloads.Update(i.AppId), "Steam 没有响应"),
            }).ToList(), "所有游戏都已是最新", DlIconCheck);
        }

        if (all || s.Nav == DlNavDone)
        {
            y = DlSection(ds, s, blocks, y, all ? "已完成" : null, recs.Count > 0 ? "清除" : null,
                () => { Cue(Sfx.Back); _ = DlClear(steamDone.Select(i => i.AppId).ToList()); }, plainButton: true);
            if (recs.Count == 0) y = DlRows(ds, s, blocks, y, "c", new(), "还没有下载记录", DlIconClock);
            foreach (var day in recs.GroupBy(r => DlDay(r.Time)))
            {
                float dy = y;
                string label = day.Key;
                // 和相册的日期分组同一种：灰字贴着下面那张卡
                blocks.Add((dy, 58, oy => CaText(ds, label, DlX + 6, oy, 600, 44, 30, RsSub, wrap: false)));
                y += 58;
                y = DlRows(ds, s, blocks, y, "c" + day.Key, day.Select(r =>
                {
                    var g = DlGame(r.AppId);
                    bool installed = g?.Installed ?? false;
                    string kind = r.Kind switch { "install" => "安装", "uninstall" => "卸载", _ => "更新" };
                    string size = r.Bytes > 0 ? (r.Kind == "uninstall" ? $"释放 {DlSize(r.Bytes)}" : DlSize(r.Bytes)) : "";
                    var row = new DlRowM
                    {
                        AppId = r.AppId, Name = DlName(r.AppId, r.Name),
                        Sub = string.Join(" · ", new[] { kind, size, DlClock(r.Time) }.Where(t => t.Length > 0)),
                    };
                    if (installed && g != null) { row.Pill = "启动"; row.Primary = true; row.Act = () => { RsCloseAll(); Cue(Sfx.Activate); LaunchOrInstall(g); }; }
                    else if (!installed && g != null) { row.Pill = "安装"; row.Act = () => DiOpen(g); }
                    return row;
                }).ToList(), null, null);
            }
        }
        float contentBottom = blocks.Count > 0 ? blocks.Max(b => b.Y + b.H) : y;

        // 焦点：按键位保住同一个目标；右列没有可按的就回左列
        if (s.Targets.Count == 0) s.Zone = 0;
        if (s.Zone == 1)
        {
            int sel = s.Targets.FindIndex(t => t.Key == s.SelKey);
            if (sel < 0) { sel = 0; s.SelKey = s.Targets[0].Key; }
            var t = s.Targets[sel];
            if (!s.Manual)
            {
                float top = t.Y - (t.Key.EndsWith("#0") ? 120 : 40), bottom = t.Y + t.H + 40;
                if (sel == 0) top = DlTop;
                if (top - s.Scroll < DlTop) s.Scroll = top - DlTop;
                if (bottom - s.Scroll > DlBottom) s.Scroll = bottom - DlBottom;
            }
        }
        s.Scroll = Math.Clamp(s.Scroll, 0, MathF.Max(0, contentBottom + 40 - DlBottom));

        // 右列一直延伸到屏幕顶，滚上去的部分在顶上渐隐（和相册一样）
        using var clip = CanvasGeometry.CreateRectangle(dev, DlX - 40, 0, DlW + 80, 1200);
        using (ds.CreateLayer(1, clip))
            foreach (var (by, bh, draw) in blocks)
            {
                float oy = by - s.Scroll;
                if (oy + bh < -40 || oy > 1240) continue;
                draw(oy);
            }
        if (s.Scroll > 1)
            using (var fade = new CanvasLinearGradientBrush(dev, RsBg, Color.FromArgb(0, RsBg.R, RsBg.G, RsBg.B)) { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(0, DlTop - 10) })
                ds.FillRectangle(DlX - 40, 0, DlW + 80, DlTop - 10, fade);
    }

    /// <summary>右列分段标题（只在「全部」里有；单独一项时左列已经说了是什么）：灰字，右边可带一个动作。</summary>
    private float DlSection(CanvasDrawingSession ds, DlState s, List<(float, float, Action<float>)> blocks, float y, string? title, string? button, Action? act, bool plainButton = false)
    {
        if (title == null && button == null) return y;
        float sy = y, h = 76;
        float bw = 0;
        if (button != null)
        {
            bw = DlPillWidth(ds, button);
            s.Targets.Add(new DlTarget { Key = "sec" + (title ?? button), X = DlX + DlW - bw, Y = sy, W = bw, H = 64, R = 32, Act = act });
        }
        blocks.Add((sy, h, oy =>
        {
            if (title != null) CaText(ds, title, DlX + 6, oy + 6, 600, 50, 34, RsSub, wrap: false);
            if (button != null)
            {
                if (plainButton) DlPill(ds, button, DlX + DlW - bw, oy, bw, 64, primary: false, ghost: true);
                else DlPill(ds, button, DlX + DlW - bw, oy, bw, 64, primary: true);
            }
        }));
        return y + h;
    }

    private float DlRows(CanvasDrawingSession ds, DlState s, List<(float, float, Action<float>)> blocks, float y, string key, List<DlRowM> rows, string? empty, Action<CanvasDrawingSession, float, float>? icon)
    {
        if (rows.Count == 0)
        {
            if (empty == null) return y;
            float ey = y;
            blocks.Add((ey, DlEmptyH, oy =>
            {
                CpCard(ds, DlX, oy, DlW, DlEmptyH, null, DlCardR);
                icon?.Invoke(ds, DlX + 66, oy + DlEmptyH / 2);
                CaText(ds, empty, DlX + 110, oy + DlEmptyH / 2 - 22, DlW - 200, 48, 30, RsSub, wrap: false);
            }));
            return y + DlEmptyH + 40;
        }
        float cardH = rows.Count * DlRowH;
        float cy0 = y;
        var seps = new List<float>();
        for (int k = 1; k < rows.Count; k++) seps.Add(k * DlRowH);
        blocks.Add((cy0, cardH, oy => CpCard(ds, DlX, oy, DlW, cardH, seps.Select(v => oy + v - 2).ToList(), DlCardR)));
        for (int k = 0; k < rows.Count; k++)
        {
            var r = rows[k];
            float ry = y + k * DlRowH;
            s.Targets.Add(new DlTarget { Key = $"{key}:{r.AppId}#{k}", X = DlX, Y = ry, W = DlW, H = DlRowH, R = k == 0 || k == rows.Count - 1 ? DlCardR : 16, Act = r.Act });
            blocks.Add((ry, DlRowH, oy => DlPaintRow(ds, r, oy)));
        }
        return y + cardH + 40;
    }

    private void DlPaintRow(CanvasDrawingSession ds, DlRowM r, float y)
    {
        CaArtSlot(ds, DlHeaderArt(r.AppId), DlX + 16, y + (DlRowH - DlArtH) / 2, DlArtW, DlArtH, 14);
        float tx = DlX + 16 + DlArtW + 30;
        float pw = r.Pill != null ? DlPillWidth(ds, r.Pill) : 0;
        float tw = DlX + DlW - 44 - pw - 30 - tx;
        CaText(ds, r.Name, tx, y + 26, tw, 50, 36, RmInk, wrap: false);
        if (r.Sub.Length > 0) CaText(ds, r.Sub, tx, y + 80, tw, 40, 26, r.Warn ? Color.FromArgb(255, 0xF0, 0x8A, 0x24) : RsSub, wrap: false);
        if (r.Pill != null) DlPill(ds, r.Pill, DlX + DlW - 44 - pw, y + (DlRowH - 64) / 2, pw, 64, r.Primary);
    }

    private static float DlPillWidth(CanvasDrawingSession ds, string text)
    {
        using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 28, FontWeight = RsWt(text), WordWrapping = CanvasWordWrapping.NoWrap };
        using var lay = new CanvasTextLayout(ds.Device, text, f, 1000, 60);
        return MathF.Max(150, (float)lay.LayoutBounds.Width + 64);
    }

    private void DlPill(CanvasDrawingSession ds, string text, float x, float y, float w, float h, bool primary, bool ghost = false)
    {
        if (primary)
        {
            using var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(x, y), EndPoint = new Vector2(x + w, y) };
            ds.FillRoundedRectangle(x, y, w, h, h / 2, h / 2, br);
        }
        else if (!ghost) ds.FillRoundedRectangle(x, y, w, h, h / 2, h / 2, GfFill3);
        using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 28, FontWeight = RsWt(text), HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
        ds.DrawText(text, new Rect(x, y, w, h), primary ? Color.FromArgb(255, 255, 255, 255) : ghost ? CpAccentInk : RmInk, f);
    }

    private void DlPaintIdle(CanvasDrawingSession ds, float y, bool steamDown)
    {
        CpCard(ds, DlX, y, DlW, 330, null, DlCardR);
        float cx = DlX + DlW / 2;
        ds.FillCircle(cx, y + 74, 46, GfFill3);
        DlIconDownload(ds, cx, y + 74, RmInk, 1.3f);
        string title = steamDown ? "Steam 没有运行" : "没有正在下载的游戏";
        using (var f = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 36, FontWeight = RsWt(title), HorizontalAlignment = CanvasHorizontalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
            ds.DrawText(title, new Rect(DlX, y + 136, DlW, 50), RmInk, f);
        DlPill(ds, steamDown ? "启动 Steam" : "浏览未安装的游戏", cx - 190, y + 216, 380, 72, primary: true);
    }

    private void DlPaintHero(CanvasDrawingSession ds, float y, float bannerH, uint id, SteamDownloads.Item? item, SteamDownloads.Overview? ov, bool paused)
    {
        var dev = ds.Device;
        float h = bannerH + 150;
        string name = DlName(id, item?.Name ?? "");
        long done = ov?.Total > 0 ? ov.Done : item?.Done ?? 0, total = ov?.Total > 0 ? ov.Total : item?.Total ?? 0;
        double pct = ov != null && ov.Percent > 0 ? ov.Percent : total > 0 ? done * 100.0 / total : 0;
        pct = Math.Clamp(pct, 0, 100);
        bool install = ov?.Install ?? item?.Install ?? false;

        using var card = CanvasGeometry.CreateRoundedRectangle(dev, DlX, y, DlW, h, DlCardR, DlCardR);
        ds.FillGeometry(card, GfCardColor);
        using (ds.CreateLayer(1, card))
        {
            // 横幅：原比例（Steam 横幅 1920×620）铺满整宽
            var bmp = AgBitmapOf(DlHeroArt(id));
            if (bmp != null) ScDrawImage(ds, bmp, DlX, y, DlW, bannerH, contain: false);
            else ds.FillRectangle(DlX, y, DlW, bannerH, GfFill3);
            using (var shade = new CanvasLinearGradientBrush(dev, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(190, 0, 0, 0)) { StartPoint = new Vector2(0, y + bannerH * 0.4f), EndPoint = new Vector2(0, y + bannerH) })
                ds.FillRectangle(DlX, y + bannerH * 0.4f, DlW, bannerH * 0.6f, shade);
            // 实时网速曲线：压在横幅下沿
            if (ov is { History.Length: > 1 } && !paused)
            {
                var hs = ov.History;
                float max = MathF.Max(1, MathF.Max(hs.Max(), ov.Peak) * 1.1f);
                // 只画有数据的那段（刚开始下载时前面全是 0：从右边长出来，不在横幅底下拉一条白线）
                int k0 = Math.Max(0, Array.FindIndex(hs, v => v > 0) - 1);
                float gx = DlX, gw = DlW, gh = 130, gb = y + bannerH;
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(gx + gw * k0 / (hs.Length - 1), gb);
                for (int k = k0; k < hs.Length; k++) pb.AddLine(gx + gw * k / (hs.Length - 1), gb - gh * hs[k] / max);
                pb.AddLine(gx + gw, gb);
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var area = CanvasGeometry.CreatePath(pb);
                using var fill = new CanvasLinearGradientBrush(dev, Color.FromArgb(110, RwC1.R, RwC1.G, RwC1.B), Color.FromArgb(20, RwC2.R, RwC2.G, RwC2.B)) { StartPoint = new Vector2(0, gb - gh), EndPoint = new Vector2(0, gb) };
                ds.FillGeometry(area, fill);
                using var pl = new CanvasPathBuilder(dev);
                pl.BeginFigure(gx + gw * k0 / (hs.Length - 1), gb - gh * hs[k0] / max);
                for (int k = k0 + 1; k < hs.Length; k++) pl.AddLine(gx + gw * k / (hs.Length - 1), gb - gh * hs[k] / max);
                pl.EndFigure(CanvasFigureLoop.Open);
                using var line = CanvasGeometry.CreatePath(pl);
                ds.DrawGeometry(line, Color.FromArgb(200, 255, 255, 255), 3, RwRoundStroke);
            }
            var white = Color.FromArgb(255, 255, 255, 255);
            CaText(ds, name, DlX + 48, y + bannerH - 136, DlW - 560, 64, 52, white, wrap: false);
            string status = paused ? "已暂停" : string.Join(" · ", new[] { install ? "下载中" : "更新中", DlEta(ov?.Eta ?? -1) }.Where(t => t.Length > 0));
            CaText(ds, status, DlX + 48, y + bannerH - 64, DlW - 560, 44, 30, Color.FromArgb(220, 255, 255, 255), wrap: false);
            using (var pf = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 120, FontWeight = new Windows.UI.Text.FontWeight(700), HorizontalAlignment = CanvasHorizontalAlignment.Right, WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(((int)pct).ToString(), new Rect(DlX + DlW - 560, y + bannerH - 170, 470, 150), white, pf);
            using (var sf = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 44, WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText("%", DlX + DlW - 86, y + bannerH - 86, white, sf);
        }
        // 下面一条：进度条 + 数字 + 暂停 / 继续
        float by = y + bannerH;
        float bx = DlX + 48, bw = DlW - 48 - 44 - 200 - 48;
        ds.FillRoundedRectangle(bx, by + 40, bw, 12, 6, 6, GfFill);
        if (pct > 0)
            using (var br = new CanvasLinearGradientBrush(dev, RwC1, RwC2) { StartPoint = new Vector2(bx, 0), EndPoint = new Vector2(bx + bw, 0) })
                ds.FillRoundedRectangle(bx, by + 40, MathF.Max(12, (float)(bw * pct / 100)), 12, 6, 6, br);
        var parts = new List<string>();
        if (total > 0) parts.Add($"{DlSize(done)} / {DlSize(total)}");
        if (!paused && ov != null)
        {
            parts.Add(DlSpeed(ov.Speed));
            if (ov.Peak > 0) parts.Add($"峰值 {DlSpeed(ov.Peak)}");
            if (ov.Disk > 0) parts.Add($"磁盘 {DlSpeed(ov.Disk)}");
        }
        CaText(ds, string.Join("  ·  ", parts), bx, by + 76, bw, 44, 28, RsSub, wrap: false);
        DlPill(ds, paused ? "继续" : "暂停", DlX + DlW - 44 - 200, by + 39, 200, 72, primary: paused);
    }

    // 图标：线条，和工具栏一套
    private static void DlIconDownload(CanvasDrawingSession ds, float cx, float cy, Color ink, float k = 1)
    {
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx, cy - 16 * k); pb.AddLine(cx, cy + 8 * k); pb.EndFigure(CanvasFigureLoop.Open);
        pb.BeginFigure(cx - 10 * k, cy - 2 * k); pb.AddLine(cx, cy + 8 * k); pb.AddLine(cx + 10 * k, cy - 2 * k); pb.EndFigure(CanvasFigureLoop.Open);
        pb.BeginFigure(cx - 14 * k, cy + 18 * k); pb.AddLine(cx + 14 * k, cy + 18 * k); pb.EndFigure(CanvasFigureLoop.Open);
        using var g = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(g, ink, 3.6f * k, RwRoundStroke);
    }

    private void DlIconQueue(CanvasDrawingSession ds, float cx, float cy)
    {
        foreach (var (dy, w) in new[] { (-9f, 26f), (0f, 26f), (9f, 16f) })
            ds.DrawLine(cx - 13, cy + dy, cx - 13 + w, cy + dy, RsSub, 3.2f, RwRoundStroke);
    }

    private void DlIconCheck(CanvasDrawingSession ds, float cx, float cy)
    {
        ds.DrawCircle(cx, cy, 15, RsSub, 3);
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx - 6.5f, cy + 0.5f); pb.AddLine(cx - 1.5f, cy + 5.5f); pb.AddLine(cx + 7, cy - 4.5f); pb.EndFigure(CanvasFigureLoop.Open);
        using var g = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(g, RsSub, 3, RwRoundStroke);
    }

    private void DlIconClock(CanvasDrawingSession ds, float cx, float cy)
    {
        ds.DrawCircle(cx, cy, 15, RsSub, 3);
        ds.DrawLine(cx, cy - 8, cx, cy, RsSub, 3, RwRoundStroke);
        ds.DrawLine(cx, cy, cx + 6, cy + 4, RsSub, 3, RwRoundStroke);
    }

    // ---------------- 输入 ----------------

    private (float X, float Y, float W, float H, float R)? DlFocus(DlState s)
    {
        if (s.Zone == 0) return DlNavRect(s.Nav);
        var t = s.Targets.FirstOrDefault(x => x.Key == s.SelKey);
        if (t == null) return null;
        float y = t.Y - s.Scroll;
        if (y + t.H < DlTop || y > DlBottom) return null;
        return (t.X, y, t.W, t.H, t.R);
    }

    /// <summary>左列 ↑↓ 换项（右列立刻换、回到顶），→ / A 进右列；右列 ↑↓ 走，← 回左列（和相册一样）。</summary>
    private bool DlMove(DlState s, Direction dir)
    {
        if (s.Zone == 0)
        {
            if (dir == Direction.Right) return DlEnterRight(s);
            if (dir is not (Direction.Up or Direction.Down)) return false;
            int n = Math.Clamp(s.Nav + (dir == Direction.Down ? 1 : -1), 0, DlNavNames.Length - 1);
            if (n == s.Nav) return false;
            s.Nav = n;
            s.Scroll = 0;
            s.SelKey = null;
            s.Manual = false;
            return true;
        }
        if (dir == Direction.Left) { s.Zone = 0; return true; }
        if (dir is not (Direction.Up or Direction.Down) || s.Targets.Count == 0) return false;
        int i = s.Targets.FindIndex(t => t.Key == s.SelKey);
        int j = Math.Clamp((i < 0 ? 0 : i) + (dir == Direction.Down ? 1 : -1), 0, s.Targets.Count - 1);
        if (j == i) return false;
        s.SelKey = s.Targets[j].Key;
        s.Manual = false;
        return true;
    }

    private bool DlEnterRight(DlState s)
    {
        if (s.Targets.Count == 0) return false;
        s.Zone = 1;
        if (!s.Targets.Any(t => t.Key == s.SelKey)) s.SelKey = s.Targets[0].Key;
        s.Manual = false;
        return true;
    }

    private void DlActivate(DlState s)
    {
        if (s.Zone == 0)
        {
            if (DlEnterRight(s)) { Cue(Sfx.Nav); RsPaintSoon(); } else Cue(Sfx.Bump);
            return;
        }
        var t = s.Targets.FirstOrDefault(x => x.Key == s.SelKey);
        if (t?.Act == null) { Cue(Sfx.Bump); return; }
        Cue(Sfx.Activate);
        t.Act();
    }

    private bool DlClick(DlState s, float x, float y)
    {
        if (x >= DlNavX && x <= DlNavX + DlNavW && y >= DlNavTop && y < DlNavTop + DlNavNames.Length * DlNavSlot)
        {
            int n = (int)((y - DlNavTop) / DlNavSlot);
            s.Zone = 0;
            if (n != s.Nav) { s.Nav = n; s.Scroll = 0; s.SelKey = null; Cue(Sfx.Nav); }
            return true;
        }
        if (x < DlX - 20 || y < 0 || y > DlBottom) return false;
        float cy = y + s.Scroll;
        // 先找按钮（小的），再找整行
        var hit = s.Targets.Where(t => x >= t.X && x <= t.X + t.W && cy >= t.Y && cy <= t.Y + t.H).OrderBy(t => t.W * t.H).FirstOrDefault();
        if (hit == null) return false;
        s.Zone = 1;
        s.SelKey = hit.Key;
        s.Manual = true;
        if (hit.Act != null) { Cue(Sfx.Activate); hit.Act(); }
        return true;
    }

    private bool DlDrag(DlState s, float dy)
    {
        float before = s.Scroll;
        s.Scroll = MathF.Max(0, s.Scroll - dy);
        s.Manual = true;
        return MathF.Abs(s.Scroll - before) > 0.5f;
    }

    // ---------------- 动作 ----------------

    private void DlBrowseUninstalled()
    {
        // 跳到 Steam 页并把筛选设成「未安装」（筛选是各页共用的那一个，和右上漏斗里选的一样）
        RsCloseAll();
        bool changed = _prefs.GridFilter != CgFilterUninstalled;
        if (changed) SaveUi(_prefs with { GridFilter = CgFilterUninstalled });
        if (_cs == null) return;
        if (_cs.Tab != 2) CsGoTab(2);   // Steam 页（RwTabs：0 首页、2 Steam、3 本地）
        else if (changed) CsRebuild();
    }

    private void DlStartSteam()
    {
        if (_steamRoot != null && File.Exists(Path.Combine(_steamRoot, "steam.exe"))) SystemInfo.Open(Path.Combine(_steamRoot, "steam.exe"), "-silent");
        else Cue(Sfx.Error);
    }

    private async Task DlUpdateAll(List<(uint Id, bool Paused)> list)
    {
        foreach (var (id, paused) in list) await (paused ? SteamDownloads.Resume(id) : SteamDownloads.Update(id));
        if (_dl is { } s) { s.Snap = await SteamDownloads.Poll() ?? s.Snap; RsPaintSoon(); }
    }

    private async Task DlClear(List<uint> steamCompleted)
    {
        await SteamDownloads.ClearRecords(steamCompleted);
        if (_dl is { } s) { s.SelKey = null; s.Snap = await SteamDownloads.Poll() ?? s.Snap; RsPaintSoon(); }
    }
}

public sealed partial class WallStage
{
    /// <summary>
    /// 单行首页 / 全部游戏里没装的游戏：左上角一颗和「正在玩」同款的深色小胶囊，里面一个白色下载箭头（12-16 jinyu：没装的游戏显示太弱）。
    /// 封面本身不压暗、不改色。装好后（appmanifest 监视刷新游戏库）胶囊自己消失。
    /// </summary>
    private void RwMarkUninstalled(CsPage p)
    {
        foreach (var c in p.Cases.Values)
        {
            bool mark = c.Item is { Installed: false } g && g.XboxAumid == null && g.ExePath == null;
            if (!mark)
            {
                if (c.NotInstalled != null) { c.Root.Children.Remove(c.NotInstalled); c.NotInstalled.Dispose(); c.NotInstalled = null; }
                continue;
            }
            if (c.NotInstalled != null) continue;
            float pw = 52, ph = 38;
            var surf = CsDraw(pw, ph, ds =>
            {
                ds.FillRoundedRectangle(0, 0, pw, ph, ph / 2, ph / 2, Color.FromArgb(165, 0x14, 0x14, 0x1E));
                ds.DrawRoundedRectangle(0.75f, 0.75f, pw - 1.5f, ph - 1.5f, ph / 2 - 0.75f, ph / 2 - 0.75f, Color.FromArgb(72, 0xFF, 0xFF, 0xFF), 1.5f);
                DlIconDownload(ds, pw / 2, ph / 2 - 1, Color.FromArgb(255, 0xFA, 0xFA, 0xFA), 0.62f);
            });
            var badge = G.Sprite(G.C.CreateSurfaceBrush(surf), relative: false);
            badge.Size = new Vector2(pw, ph);
            badge.Offset = new Vector3(18, 19, 0);
            c.Root.Children.InsertAtTop(badge);
            c.NotInstalled = badge;
        }
    }
}
