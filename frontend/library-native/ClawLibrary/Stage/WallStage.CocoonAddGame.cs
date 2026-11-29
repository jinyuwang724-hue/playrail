// Cocoon 主题的添加 / 重新识别游戏（11-29 jinyu 批的原型：https://claude.ai/artifact/LDJKUErgVvgy2wUd41GrsH）。
// 全部用二级页（RsPage）这一套面板：
//   ① 选择程序：常用文件夹 + 各个盘 → 一层层进去；有两款以上游戏的文件夹顶上一行「把这里全部加入」，exe 按 A 开始识别
//   ② 识别中：六步一屏（线索 / 名称 / 查库 / 判定 / 资料 / 图片），每步右边写结果，左边先出现找到的竖封面
//   ③ 确认：竖封面 + 完整横幅 + 标志按原比例摆；名称 / 匹配 / 封面 / 资料 / 加入 Steam；Y ✓ 加进游戏库
//   ④ 选匹配：拿不准时列候选（小封面、原名、中文名 · 年份 · 开发商、来源、分数），顶上搜索框可改名重搜
//   ⑤ 整个文件夹：逐款识别，待确认 → 没找到 → 「已自动认出 N 款」折成一行；Y ✓ 先加认好的
// 识别流程在 Data/LocalScrape.cs。封面统一 Steam 标准五种图，来源 SteamGridDB → Steam 官方 → VNDB。
// 资料（开发商、简介……）和编号（_vndb / _sgdb / _bangumi / _steam）、每项来源（_src_字段）写进游戏库的 game-meta.json。
using System.Numerics;
using System.Text.Json;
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
    private sealed class CaGame
    {
        public required string Path;        // exe（或游戏文件夹）
        public LsClue? Clue;
        public LsResult? Res;
        public LsCand? Pick;
        public LsFetched? Got;
        public string Name = "";
        public bool Steam = true;
        public readonly string[] StepText = new string[6];
        public int Step;                    // 已完成第几步（0–6）
        public bool Busy, Failed;
        public readonly Dictionary<string, int> ArtPick = new();
        /// <summary>重新识别：改的是游戏库里已有的这款。</summary>
        public LibraryItem? Edit;
        public string Title => Name.Length > 0 ? Name : Clue != null ? LocalScrape.Clean(Clue.FolderName).Full : System.IO.Path.GetFileName(Path);
        public string State => Got != null ? "auto" : Res?.State ?? "";
        public string? ArtUrl(string kind) => Got != null && Got.Art.TryGetValue(kind, out var l) && l.Count > 0 ? l[Math.Clamp(ArtPick.GetValueOrDefault(kind), 0, l.Count - 1)].Url : null;
    }

    private sealed class CaBatch
    {
        public string Folder = "";
        public readonly List<CaGame> Games = new();
        public int Done;
        public bool Busy, Saved;
    }

    private static readonly string[] CaStepNames = { "线索", "名称", "查库", "判定", "资料", "图片" };
    private const float CaX = 136, CaW = 1648, CaTop = 214, CaBottom = 1100;

    // ================================================================ 入口

    /// <summary>设置 › 游戏库 › 添加游戏（Cocoon 主题）：关掉控制中心，在首页上开添加面板。</summary>
    private bool CaOpenAdd()
    {
        if (CurrentTheme != UiTheme.Cocoon || _cs?.Page == null) return false;
        bool cc = _ccOpen;
        if (cc) { _ccFadeClose = true; CloseControlCenter(); }   // 正常关控制中心（首页淡回来）；只 Hide 不复原首页会黑屏
        After(cc ? 320 : 0, () => CaOpenSheet(CaBrowsePage(null)));
        return true;
    }

    /// <summary>设置 › 收进文件夹里的游戏（Cocoon 主题）：直接进整个文件夹的结果页。</summary>
    private bool CaOpenFolders()
    {
        if (CurrentTheme != UiTheme.Cocoon || _cs?.Page == null || _prefs.Folders.Length == 0) return false;
        if (_ccOpen) { _ccFadeClose = true; CloseControlCenter(); }   // 正常关控制中心（首页淡回来）；只 Hide 不复原首页会黑屏
        After(320, () => { if (CaOpenSheet(CaBrowsePage(null))) CaStartBatch(_prefs.Folders.Length == 1 ? _prefs.Folders[0] : null); });
        return true;
    }

    private bool CaOpenSheet(RsPage first)
    {
        if (_cs?.Page is not { } p) return false;
        RsOpen(new LibraryItem { Id = "__add", Title = "添加游戏", Kind = ItemKind.Game }, p, first);
        return true;
    }

    /// <summary>栈顶这页换成另一页（识别中 → 确认 / 选匹配），不经过上一页。</summary>
    private void CaReplace(RsPage page)
    {
        if (_rs is not { } rs || rs.Stack.Count == 0) return;
        rs.Stack.RemoveAt(rs.Stack.Count - 1);
        RsPush(page);
    }

    // ================================================================ ① 选择程序

    private RsPage CaBrowsePage(string? path) => new()
    {
        Title = path == null ? "添加游戏" : System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path,
        NoY = true,
        Build = () => CaBrowseRows(path),
    };

    private List<RsRow> CaBrowseRows(string? path)
    {
        var rows = new List<RsRow>();
        if (path == null)
        {
            foreach (var f in _prefs.Folders.Where(Directory.Exists))
            {
                var dir = f;
                rows.Add(new RsRow { Kind = RsKind.Nav, Icon = "stack", Title = f, Value = $"{FolderGames.Count(f)} 款", Press = () => RsPush(CaBrowsePage(dir)) });
            }
            bool first = true;
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
            {
                var root = d.RootDirectory.FullName;
                rows.Add(new RsRow { Kind = RsKind.Nav, Icon = "", Title = root.TrimEnd('\\'), Value = d.VolumeLabel, Break = first && rows.Count > 0, Press = () => RsPush(CaBrowsePage(root)) });
                first = false;
            }
            return rows;
        }
        var known = LgGames().Select(g => Str(g["exe"]) ?? "").Where(s => s.Length > 0).ToList();
        int games = 0;
        try { games = FolderGames.Scan(path, known).Count; } catch { }
        if (games >= 2)
            rows.Add(new RsRow { Kind = RsKind.Nav, Icon = "stack", Title = "把这里全部加入", Value = $"{games} 款", Press = () => CaStartBatch(path) });
        bool brk = rows.Count > 0;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(path).OrderBy(d => d, StringComparer.CurrentCulture).Take(200))
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                var target = dir;
                rows.Add(new RsRow { Kind = RsKind.Nav, Icon = "", Title = info.Name, Break = brk, Press = () => RsPush(CaBrowsePage(target)) });
                brk = false;
            }
            foreach (var exe in Directory.EnumerateFiles(path, "*.exe").OrderBy(f => f, StringComparer.CurrentCulture).Take(200))
            {
                long mb = 0;
                try { mb = new FileInfo(exe).Length >> 20; } catch { }
                var target = exe;
                rows.Add(new RsRow { Kind = RsKind.Nav, Icon = "pad", Title = System.IO.Path.GetFileName(exe), Value = $"{mb} MB", Break = brk, Press = () => CaStartSingle(target) });
                brk = false;
            }
        }
        catch (Exception ex) { rows.Add(new RsRow { Kind = RsKind.Info, Title = "打不开这个文件夹", Value = ex.GetType().Name }); }
        if (rows.Count == 0) rows.Add(new RsRow { Kind = RsKind.Info, Title = "这里没有文件夹和程序" });
        return rows;
    }

    private void CaStartSingle(string exe)
    {
        var known = LgGames().FirstOrDefault(g => string.Equals(Str(g["exe"]), exe, StringComparison.OrdinalIgnoreCase));
        if (known != null) { Cue(Sfx.Bump); Toast($"「{Str(known["name"])}」已经在游戏库里"); return; }
        var g = new CaGame { Path = exe };
        Cue(Sfx.Activate);
        RsPush(CaIdentifyPage(g));
        _ = CaRun(g, single: true);
    }

    // ================================================================ 识别（1–6 步）

    private void CaRepaint() => _dq.TryEnqueue(RsPaintSoon);

    private async Task CaRun(CaGame g, bool single)
    {
        g.Busy = true;
        try
        {
            g.Clue = await Task.Run(() => LocalScrape.Collect(g.Path));
            if (g.Clue == null) { g.Failed = true; g.StepText[0] = "这里没有游戏程序"; return; }
            g.Res = await LocalScrape.Identify(g.Clue, (step, text) => { g.StepText[step - 1] = text; g.Step = step; CaRepaint(); });
            if (g.Res.State == "auto" && g.Res.Top != null) await CaFetch(g, g.Res.Top.C);
            else { g.Step = 4; g.StepText[4] = g.StepText[5] = ""; }
        }
        catch (Exception ex) { Log.Warn($"identify {g.Path}: {ex.Message}"); g.Failed = true; g.StepText[Math.Min(5, g.Step)] = "出错了：" + ex.GetType().Name; }
        finally { g.Busy = false; CaRepaint(); }
        if (!single || g.Failed) return;
        _dq.TryEnqueue(() =>
        {
            if (_rs is not { } rs || rs.Stack.Count == 0 || rs.Stack[^1].Title != "正在识别") return;
            CaReplace(g.Got != null ? CaConfirmPage(g) : CaMatchPage(g, then: null));
        });
    }

    private async Task CaFetch(CaGame g, LsCand c)
    {
        g.Pick = c;
        g.Step = 4;
        g.StepText[4] = "正在取资料";
        CaRepaint();
        g.Got = await LocalScrape.Fetch(c, g.Clue);
        g.StepText[4] = g.Got.Fields.Count == 0 ? "没有资料" : string.Join(" · ", g.Got.Fields.Values.Select(v => v.Src.Split(' ')[0]).Distinct());
        g.Step = 5;
        int kinds = LocalScrape.Kinds.Count(k => g.Got.Art.TryGetValue(k.Kind, out var l) && l.Count > 0);
        string src = g.Got.Art.Values.SelectMany(l => l.Take(1)).Select(a => a.Src).GroupBy(s => s).OrderByDescending(x => x.Count()).FirstOrDefault()?.Key ?? "";
        g.StepText[5] = $"{src} {kinds} / 5".Trim();
        g.Step = 6;
        if (g.Edit == null)
        {
            string? title = g.Got.Fields.TryGetValue("title", out var t) ? t.V : null;
            g.Name = title ?? LocalScrape.Clean(g.Clue?.FolderName ?? "").Full;
        }
        CaRepaint();
    }

    // ================================================================ ② 识别中

    private RsPage CaIdentifyPage(CaGame g) => new()
    {
        Title = "正在识别",
        NoY = true,
        Build = () => new(),
        Lock = () => g.Busy,
        Move = _ => false,
        Activate = () => Cue(Sfx.Bump),
        PaintHeaderExtra = ds => CaPaintBar(ds, g.Step / 6f),
        Paint = ds => CaPaintIdentify(ds, g),
    };

    private static void CaPaintBar(CanvasDrawingSession ds, float f, float right = 1784)
    {
        float w = 560, x0 = right - w, y = 160, h = 10;
        ds.FillRoundedRectangle(x0, y, w, h, h / 2, h / 2, Ck(Color.FromArgb(255, 0xE2, 0xE3, 0xE7)));
        using var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(x0, y), EndPoint = new Vector2(x0 + w, y) };
        ds.FillRoundedRectangle(x0, y, w * Math.Clamp(f, 0.04f, 1f), h, h / 2, h / 2, br);
    }

    private void CaPaintIdentify(CanvasDrawingSession ds, CaGame g)
    {
        // 左：竖封面（先出来的那张）+ 名字
        float cw = 420, ch = 630, cx = CaX, cy = CaTop + 20;
        CaArtSlot(ds, g.ArtUrl("p") ?? g.Res?.Top?.C.Thumb, cx, cy, cw, ch, 24);
        CaText(ds, g.Title, cx, cy + ch + 28, cw, 46, 40, RmInk, wrap: false);
        CaText(ds, g.Path, cx, cy + ch + 86, cw, 70, 26, RsSub, wrap: true);
        // 右：六步
        float x = cx + cw + 48, w = CaX + CaW - x, rh = 112, y0 = cy;
        ScCard(ds, x, y0, w, rh * 6);
        for (int i = 0; i < 6; i++)
        {
            float y = y0 + i * rh;
            if (i > 0) ds.FillRectangle(x + 30, y - 1, w - 60, 2, RsLine);
            int state = g.Failed && i == Math.Min(5, g.Step) ? 3 : i < g.Step ? 1 : i == g.Step && g.Busy ? 2 : 0;
            CaStepDot(ds, x + 66, y + rh / 2, state);
            CaText(ds, CaStepNames[i], x + 120, y + rh / 2 - 24, 200, 48, 36, i <= g.Step ? RmInk : RsSub, wrap: false);
            if (g.StepText[i] is { Length: > 0 } t)
                CaText(ds, t, x + 300, y + rh / 2 - 22, w - 340, 44, 30, state == 3 ? Color.FromArgb(255, 0xD4, 0x2A, 0x2A) : RsSub, wrap: false, right: true);
        }
    }

    private void CaStepDot(CanvasDrawingSession ds, float cx, float cy, int state)
    {
        float r = 22;
        if (state == 1)
        {
            ds.FillCircle(cx, cy, r, CpAccentInk);
            using var pb = new CanvasPathBuilder(ds.Device);
            pb.BeginFigure(cx - 10, cy); pb.AddLine(cx - 3, cy + 8); pb.AddLine(cx + 11, cy - 8); pb.EndFigure(CanvasFigureLoop.Open);
            using var tick = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(tick, Color.FromArgb(255, 0xFA, 0xFA, 0xFA), 5, RwRoundStroke);
        }
        else if (state == 2)
        {
            ds.DrawCircle(cx, cy, r - 3, Ck(Color.FromArgb(255, 0xE3, 0xDC, 0xFF)), 6);
            using var pb = new CanvasPathBuilder(ds.Device);
            float a0 = (float)(Environment.TickCount64 % 1200 / 1200.0 * Math.PI * 2);
            pb.BeginFigure(cx + (r - 3) * MathF.Cos(a0), cy + (r - 3) * MathF.Sin(a0));
            pb.AddArc(new Vector2(cx, cy), r - 3, r - 3, a0, MathF.PI / 2);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var arc = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(arc, CpAccentInk, 6, RwRoundStroke);
            After(120, CaRepaint);   // 转圈：识别中每 120 ms 重画一次
        }
        else if (state == 3) { ds.FillCircle(cx, cy, r, Color.FromArgb(255, 0xD4, 0x2A, 0x2A)); ds.DrawLine(cx - 8, cy - 8, cx + 8, cy + 8, Colors.White, 5, RwRoundStroke); ds.DrawLine(cx + 8, cy - 8, cx - 8, cy + 8, Colors.White, 5, RwRoundStroke); }
        else ds.DrawCircle(cx, cy, r - 3, Ck(Color.FromArgb(255, 0xD8, 0xD8, 0xDE)), 5);
    }

    // ================================================================ ③ 确认

    private sealed class CaFocus { public int Sel; }

    private RsPage CaConfirmPage(CaGame g)
    {
        var f = new CaFocus();
        var page = new RsPage
        {
            Title = g.Edit != null ? "重新识别" : "添加游戏",
            Build = () => new(),
            Paint = ds => CaPaintConfirm(ds, g, f),
            Move = dir => CaMoveList(f, dir, CaConfirmRows(g).Count),
            Activate = () => CaConfirmActivate(g, f),
            Dirty = () => false,
            Save = () => { if (g.Edit != null) CaApplyEdit(g); else CaSaveNew(g, quiet: false); },
        };
        return page;
    }

    private List<(string Icon, string Title, string Value, string? Chip, bool? Toggle, bool Nav)> CaConfirmRows(CaGame g)
    {
        var rows = new List<(string, string, string, string?, bool?, bool)>();
        if (g.Edit == null) rows.Add(("abc", "名称", g.Title, null, null, false));
        string match = g.Pick == null ? "没有" : $"{(g.Pick.Name.Length > 0 ? g.Pick.Name : g.Got?.Fields.GetValueOrDefault("title").V ?? g.Pick.Id)} · {LocalScrape.SourceName(g.Pick.Source)}";
        string? chip = g.Res?.Top is { } top && g.Res.State == "auto" && top.C == g.Pick ? $"自动 · {top.Score}" : g.Pick != null ? "已选" : null;
        rows.Add(("scrape", "匹配", match, chip, null, true));
        int kinds = g.Got == null ? 0 : LocalScrape.Kinds.Count(k => g.Got.Art.TryGetValue(k.Kind, out var l) && l.Count > 0);
        string artSrc = g.Got?.Art.Values.SelectMany(l => l.Take(1)).Select(a => a.Src).FirstOrDefault() ?? "";
        rows.Add(("artwork", "封面", $"{kinds} / 5 · {artSrc}".TrimEnd(' ', '·'), null, null, true));
        string meta = g.Got == null || g.Got.Fields.Count == 0 ? "没有" : string.Join(" · ", g.Got.Fields.Values.Select(v => v.Src.Split(' ')[0]).Distinct());
        rows.Add(("info", "资料", meta, null, null, true));
        if (g.Edit == null) rows.Add(("steam", "加入 Steam", "", null, g.Steam, false));
        return rows;
    }

    private void CaPaintConfirm(CanvasDrawingSession ds, CaGame g, CaFocus f)
    {
        // 封面带：竖封面 2:3 + 横幅 3.1:1 + 标志压在横幅上，整组居中，都按原比例
        float bh = 330, cw = bh * 2 / 3, hw = bh * 3840 / 1240, gap = 30, total = cw + gap + hw;
        float x0 = CaX + (CaW - total) / 2, y0 = CaTop;
        CaArtSlot(ds, g.ArtUrl("p"), x0, y0, cw, bh, 20);
        float hx = x0 + cw + gap;
        CaArtSlot(ds, g.ArtUrl("hero"), hx, y0, hw, bh, 24);
        if (AgBitmapOf(g.ArtUrl("logo")) is { } logo)
            ScDrawImage(ds, logo, hx + 40, y0 + bh - 40 - 130, 440, 130, contain: true, alignLeft: true);
        // 行
        var rows = CaConfirmRows(g);
        float ry = y0 + bh + 40, rh = 104;
        CaRows(ds, rows, ry, rh, f.Sel);
    }

    private void CaRows(CanvasDrawingSession ds, List<(string Icon, string Title, string Value, string? Chip, bool? Toggle, bool Nav)> rows, float y0, float rh, int sel)
    {
        ScCard(ds, CaX, y0, CaW, rh * rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var (icon, title, value, chip, toggle, nav) = rows[i];
            float y = y0 + i * rh, cy = y + rh / 2;
            if (i > 0) ds.FillRectangle(CaX + 30, y - 1, CaW - 60, 2, RsLine);
            if (icon.Length > 0) RsGlyph(ds, icon, CaX + 62, cy, RmInk, 0.9f);
            CaText(ds, title, CaX + 116, cy - 24, 420, 48, 36, RmInk, wrap: false);
            float right = CaX + CaW - 40;
            if (nav) { CaChevron(ds, right - 10, cy); right -= 44; }
            if (toggle is bool on) { CaToggle(ds, right - 120, cy, on); right -= 140; }
            float vw = right - (CaX + 560);
            if (chip != null)
            {
                float chw = CaChip(ds, chip, right, cy, chip.StartsWith("自动") ? 1 : 0);
                right -= chw + 18; vw -= chw + 18;
            }
            if (value.Length > 0) CaText(ds, value, CaX + 560, cy - 21, Math.Max(40, right - CaX - 560), 42, 30, RsSub, wrap: false, right: true);
            if (i == sel) RaFocusRect(ds, CaX, y, CaW, rh, i == 0 || i == rows.Count - 1 ? 30 : 12);
        }
    }

    private static bool CaMoveList(CaFocus f, Direction dir, int n)
    {
        if (dir == Direction.Up && f.Sel > 0) { f.Sel--; return true; }
        if (dir == Direction.Down && f.Sel < n - 1) { f.Sel++; return true; }
        return false;
    }

    private void CaConfirmActivate(CaGame g, CaFocus f)
    {
        var rows = CaConfirmRows(g);
        if (f.Sel >= rows.Count || _rs is not { } rs) return;
        switch (rows[f.Sel].Title)
        {
            case "名称":
                RsBeginEdit(rs, new RsRow { Kind = RsKind.Field, Title = "名称", Value = g.Name, Commit = v => { if (v.Length > 0) g.Name = v; } });
                break;
            case "匹配":
                Cue(Sfx.Activate);
                RsPush(CaMatchPage(g, then: CaConfirmPage));
                break;
            case "封面":
                if (g.Got == null) { Cue(Sfx.Bump); return; }
                Cue(Sfx.Activate);
                RsPush(CaArtPage(g));
                break;
            case "资料":
                Cue(Sfx.Activate);
                RsPush(CaFieldsPage(g));
                break;
            case "加入 Steam":
                g.Steam = !g.Steam;
                Cue(g.Steam ? Sfx.ToggleOn : Sfx.ToggleOff);
                break;
        }
    }

    /// <summary>资料：每一项和它的来源（只读；进了游戏库以后在 编辑 › 编辑元数据 里改）。</summary>
    private RsPage CaFieldsPage(CaGame g) => new()
    {
        Title = "资料",
        NoY = true,
        Build = () =>
        {
            var rows = new List<RsRow>();
            foreach (var (key, title, _) in RsMetaFields.Prepend(("original", "原名", false)))
                if (g.Got?.Fields.TryGetValue(key, out var v) == true)
                    rows.Add(new RsRow { Kind = RsKind.Info, Title = $"{title} · {v.Src}", Value = v.V });
            if (rows.Count == 0) rows.Add(new RsRow { Kind = RsKind.Info, Title = "没有找到资料" });
            return rows;
        },
    };

    // ================================================================ 封面（Steam 标准五种图）

    private sealed class CaArtState { public int Tab, Idx; }

    private RsPage CaArtPage(CaGame g)
    {
        var a = new CaArtState();
        return new RsPage
        {
            Title = "封面",
            NoY = true,
            Build = () => new(),
            PaintHeaderExtra = ds => CaPaintKindTabs(ds, a.Tab),
            Paint = ds => CaPaintArtGrid(ds, g, a),
            Tab = d => { a.Tab = (a.Tab + d + LocalScrape.Kinds.Length) % LocalScrape.Kinds.Length; a.Idx = Math.Clamp(g.ArtPick.GetValueOrDefault(LocalScrape.Kinds[a.Tab].Kind), 0, 99); },
            Move = dir =>
            {
                int n = CaArtList(g, a.Tab).Count;
                int j = dir switch { Direction.Left => a.Idx - 1, Direction.Right => a.Idx + 1, Direction.Up => a.Idx - CaArtCols(a.Tab), _ => a.Idx + CaArtCols(a.Tab) };
                if (j < 0 || j >= n) return false;
                a.Idx = j; return true;
            },
            Activate = () =>
            {
                if (a.Idx >= CaArtList(g, a.Tab).Count) { Cue(Sfx.Bump); return; }
                g.ArtPick[LocalScrape.Kinds[a.Tab].Kind] = a.Idx;
                Cue(Sfx.Positive);
            },
        };
    }

    private static List<LsArt> CaArtList(CaGame g, int tab) => g.Got != null && g.Got.Art.TryGetValue(LocalScrape.Kinds[tab].Kind, out var l) ? l : new();
    private static int CaArtCols(int tab) => LocalScrape.Kinds[tab].Kind switch { "p" => 5, "icon" => 6, _ => 2 };

    /// <summary>标题栏中间的分段胶囊：LB · 竖封面 横封面 背景 标志 图标 · RB，每格下面一行 Steam 标准尺寸。</summary>
    private void CaPaintKindTabs(CanvasDrawingSession ds, int tab)
    {
        var kinds = LocalScrape.Kinds;
        float x = 700, y = 98, h = 88, w = 1080;
        ds.FillRoundedRectangle(x, y, w, h, 44, 44, Ck(Color.FromArgb(255, 0xE2, 0xE3, 0xE7)));
        RaShoulder(ds, x + 22, y + 26, "LB");
        RaShoulder(ds, x + w - 58, y + 26, "RB");
        float cellW = (w - 160) / kinds.Length;
        for (int i = 0; i < kinds.Length; i++)
        {
            float cx = x + 80 + i * cellW;
            bool on = i == tab;
            if (on) ds.FillRoundedRectangle(cx + 4, y + 8, cellW - 8, h - 16, 32, 32, Ck(Color.FromArgb(255, 0xFA, 0xFA, 0xFA)));
            using var f1 = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 30, HorizontalAlignment = CanvasHorizontalAlignment.Center };
            ds.DrawText(kinds[i].Title, new Windows.Foundation.Rect(cx, y + 10, cellW, 40), on ? CpAccentInk : RsSub, f1);
            using var f2 = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 19, HorizontalAlignment = CanvasHorizontalAlignment.Center };
            ds.DrawText(kinds[i].Size, new Windows.Foundation.Rect(cx, y + 50, cellW, 28), RsSub, f2);
        }
    }

    private void CaPaintArtGrid(CanvasDrawingSession ds, CaGame g, CaArtState a)
    {
        string kind = LocalScrape.Kinds[a.Tab].Kind;
        var list = CaArtList(g, a.Tab);
        if (list.Count == 0) { RaEmpty(ds, CaX + CaW / 2, 640, "没有找到" + LocalScrape.Kinds[a.Tab].Title, 1); return; }
        int cols = CaArtCols(a.Tab);
        float gap = 30, cellW = (CaW - gap * (cols - 1)) / cols;
        float ratio = kind switch { "p" => 1.5f, "header" => 430f / 920, "hero" => 1240f / 3840, "logo" => 0.42f, _ => 1f };
        float cellH = cellW * ratio, pitch = cellH + 90;
        int rowsVis = Math.Max(1, (int)((CaBottom - CaTop) / pitch));
        int top = Math.Max(0, a.Idx / cols - rowsVis + 1);
        int pick = g.ArtPick.GetValueOrDefault(kind);
        for (int i = top * cols; i < list.Count && i < (top + rowsVis) * cols; i++)
        {
            var art = list[i];
            float x = CaX + i % cols * (cellW + gap), y = CaTop + 10 + (i / cols - top) * pitch;
            CaArtSlot(ds, art.Thumb, x, y, cellW, cellH, 16, contain: kind is "logo" or "icon");
            if (i == pick) RaCheck(ds, x + cellW - 28, y + 28);
            float cx = x;
            cx += CaChipLeft(ds, art.Src, cx, y + cellH + 34, 0) + 12;
            if (art.W > 0) CaChipLeft(ds, art.SteamSize(kind) ? $"{art.W}×{art.H}" : "尺寸不符", cx, y + cellH + 34, art.SteamSize(kind) ? 1 : 2);
            if (i == a.Idx) RaFocusRect(ds, x, y, cellW, cellH, 16);
        }
    }

    // ================================================================ ④ 选匹配

    private sealed class CaMatchState
    {
        public int Sel = 1;
        public string Query = "";
        public bool Searching, Fetching;
    }

    /// <summary>then：选定并取完资料以后换成哪一页（null = 确认页；整个文件夹里点进来的给 null 外加退回）。</summary>
    private RsPage CaMatchPage(CaGame g, Func<CaGame, RsPage>? then, Action? backToBatch = null)
    {
        var m = new CaMatchState { Query = g.Clue != null ? LocalScrape.Clean(g.Clue.FolderName).Full : g.Title };
        if ((g.Res?.Ranked.Count ?? 0) == 0) m.Sel = 0;
        return new RsPage
        {
            Title = "选择匹配",
            NoY = true,
            Build = () => new(),
            Lock = () => m.Fetching,
            Paint = ds => CaPaintMatch(ds, g, m),
            Move = dir =>
            {
                int n = 1 + Math.Min(12, g.Res?.Ranked.Count ?? 0);
                if (dir == Direction.Up && m.Sel > 0) { m.Sel--; return true; }
                if (dir == Direction.Down && m.Sel < n - 1) { m.Sel++; return true; }
                return false;
            },
            Activate = () =>
            {
                if (m.Fetching || m.Searching || _rs is not { } rs) { Cue(Sfx.Bump); return; }
                if (m.Sel == 0)
                {
                    RsBeginEdit(rs, new RsRow { Kind = RsKind.Field, Title = "搜索", Value = m.Query, Commit = q => { if (q.Length > 0) { m.Query = q; _ = CaResearch(g, m); } } });
                    return;
                }
                var c = g.Res!.Ranked[m.Sel - 1].C;
                Cue(Sfx.Activate);
                m.Fetching = true;
                _ = Task.Run(async () =>
                {
                    try { await CaFetch(g, c); }
                    catch (Exception ex) { Log.Warn($"match fetch: {ex.Message}"); }
                    _dq.TryEnqueue(() =>
                    {
                        m.Fetching = false;
                        if (_rs is not { } r2 || r2.Stack.Count == 0 || r2.Stack[^1].Title != "选择匹配") return;
                        if (backToBatch != null) { RsPop(); backToBatch(); return; }
                        // 从确认页点「匹配」进来的：退回去时确认页要换成新的结果
                        if (r2.Stack.Count >= 2 && (r2.Stack[^2].Title is "添加游戏" or "重新识别") && r2.Stack[^2].Paint != null) { r2.Stack.RemoveAt(r2.Stack.Count - 2); }
                        CaReplace((then ?? CaConfirmPage)(g));
                    });
                });
            },
        };
    }

    private async Task CaResearch(CaGame g, CaMatchState m)
    {
        if (g.Clue == null) return;
        m.Searching = true;
        CaRepaint();
        try { g.Res = await LocalScrape.Identify(g.Clue, null, m.Query); }
        catch (Exception ex) { Log.Warn($"research: {ex.Message}"); }
        m.Searching = false;
        m.Sel = (g.Res?.Ranked.Count ?? 0) > 0 ? 1 : 0;
        CaRepaint();
    }

    private void CaPaintMatch(CanvasDrawingSession ds, CaGame g, CaMatchState m)
    {
        // 搜索框
        float sy = CaTop, sh = 104;
        ScCard(ds, CaX, sy, CaW, sh);
        CaSearchGlyph(ds, CaX + 62, sy + sh / 2);
        CaText(ds, m.Query, CaX + 116, sy + sh / 2 - 24, CaW - 420, 48, 36, RmInk, wrap: false);
        string state = m.Searching ? "正在搜索" : m.Fetching ? "正在取资料" : g.Res?.State == "confirm" ? "待确认" : (g.Res?.Ranked.Count ?? 0) == 0 ? "没找到" : "";
        if (state.Length > 0) CaChip(ds, state, CaX + CaW - 40, sy + sh / 2, state == "没找到" ? 3 : 2);
        if (m.Sel == 0) RaFocusRect(ds, CaX, sy, CaW, sh, 30);
        // 候选
        var list = g.Res?.Ranked.Take(12).ToList() ?? new();
        if (list.Count == 0) { RaEmpty(ds, CaX + CaW / 2, 680, m.Searching ? "正在搜索…" : "没有候选，按 A 改名字再搜", 1); return; }
        float ly = sy + sh + 28, rh = 150;
        int vis = (int)((CaBottom - ly) / rh);
        int top = Math.Max(0, m.Sel - vis);
        int count = Math.Min(vis, list.Count - top);
        ScCard(ds, CaX, ly, CaW, rh * count);
        for (int k = 0; k < count; k++)
        {
            int i = top + k;
            var s = list[i];
            float y = ly + k * rh, cy = y + rh / 2;
            if (k > 0) ds.FillRectangle(CaX + 30, y - 1, CaW - 60, 2, RsLine);
            CaArtSlot(ds, s.C.Thumb, CaX + 34, y + 15, 80, 120, 10, contain: s.C.Source == "steam");
            CaText(ds, s.C.Name, CaX + 140, y + 26, 1000, 50, 36, RmInk, wrap: false);
            string sub = string.Join(" · ", new[] { s.C.Zh, s.C.Year, s.C.Dev.FirstOrDefault() }.Where(x => !string.IsNullOrEmpty(x)));
            if (sub.Length > 0) CaText(ds, sub, CaX + 140, y + 82, 1000, 40, 26, RsSub, wrap: false);
            using (var sf = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 40, FontWeight = new Windows.UI.Text.FontWeight(600), HorizontalAlignment = CanvasHorizontalAlignment.Right })
                ds.DrawText(s.Score.ToString(), new Windows.Foundation.Rect(CaX + CaW - 160, cy - 28, 120, 56), s.Score >= 90 ? Color.FromArgb(255, 0x18, 0x79, 0x4A) : s.Score >= 60 ? Color.FromArgb(255, 0x8A, 0x5A, 0x00) : RsSub, sf);
            CaChip(ds, LocalScrape.SourceName(s.C.Source), CaX + CaW - 180, cy, 0);
            if (m.Sel == i + 1) RaFocusRect(ds, CaX, y, CaW, rh, k == 0 || k == count - 1 ? 30 : 12);
        }
    }

    // ================================================================ ⑤ 整个文件夹

    private void CaStartBatch(string? folder)
    {
        var known = LgGames().Select(x => Str(x["exe"]) ?? "").Where(s => s.Length > 0).ToList();
        var b = new CaBatch { Folder = folder ?? "" };
        var games = folder != null ? FolderGames.Scan(folder, known) : _prefs.Folders.SelectMany(f => FolderGames.Scan(f, known)).ToList();
        foreach (var (_, exe) in games) b.Games.Add(new CaGame { Path = exe });
        if (b.Games.Count == 0) { Cue(Sfx.Bump); Toast("这里的游戏都已经在游戏库里了"); return; }
        Cue(Sfx.Activate);
        RsPush(CaBatchPage(b));
        _ = CaRunBatch(b);
    }

    private async Task CaRunBatch(CaBatch b)
    {
        b.Busy = true;
        foreach (var g in b.Games)
        {
            await CaRun(g, single: false);
            b.Done++;
            CaRepaint();
        }
        b.Busy = false;
        CaRepaint();
    }

    private List<CaGame> CaBatchOrder(CaBatch b) =>
        b.Games.Where(g => g.Res != null && g.State == "confirm").Concat(b.Games.Where(g => g.Failed || g.Res != null && g.State == "none")).ToList();

    private RsPage CaBatchPage(CaBatch b)
    {
        var f = new CaFocus();
        RsPage page = null!;
        page = new RsPage
        {
            Title = b.Folder.Length > 0 ? "添加 " + b.Folder.TrimEnd('\\') : "添加文件夹里的游戏",
            Build = () => new(),
            PaintHeaderExtra = ds =>
            {
                int auto = b.Games.Count(x => x.State == "auto");
                string t = b.Busy ? $"{b.Done} / {b.Games.Count}" : $"加入 {auto} 款";
                // 右上角留给 Y 胶囊（1652 起）：计数和进度条都收在它左边
                CaText(ds, t, 1020, b.Busy ? 92 : 108, 590, 56, 32, b.Busy ? RsSub : CpAccentInk, wrap: false, right: true);
                if (b.Busy) CaPaintBar(ds, b.Done / (float)Math.Max(1, b.Games.Count), right: 1610);
            },
            Paint = ds => CaPaintBatch(ds, b, f),
            Move = dir => CaMoveList(f, dir, CaBatchOrder(b).Count + 1),
            Activate = () =>
            {
                var order = CaBatchOrder(b);
                if (f.Sel == order.Count)
                {
                    Cue(Sfx.Activate);
                    RsPush(new RsPage
                    {
                        Title = "已自动认出", NoY = true,
                        Build = () => b.Games.Where(x => x.State == "auto").Select(x => new RsRow { Kind = RsKind.Info, Title = x.Title, Value = x.Pick != null ? $"{x.Pick.Name} · {LocalScrape.SourceName(x.Pick.Source)}" : "" }).DefaultIfEmpty(new RsRow { Kind = RsKind.Info, Title = b.Busy ? "还在识别" : "没有" }).ToList(),
                    });
                    return;
                }
                if (f.Sel >= order.Count) return;
                var g = order[f.Sel];
                if (g.Clue == null) { Cue(Sfx.Bump); return; }
                Cue(Sfx.Activate);
                RsPush(CaMatchPage(g, then: null, backToBatch: () => { f.Sel = Math.Min(f.Sel, Math.Max(0, CaBatchOrder(b).Count)); RsPaintSoon(); }));
            },
            Dirty = () => false,
            Save = () =>
            {
                var auto = b.Games.Where(x => x.State == "auto").ToList();
                if (auto.Count == 0) { Toast("还没有认好的游戏"); return; }
                b.Saved = true;
                _ = Task.Run(async () =>
                {
                    int ok = 0;
                    foreach (var g in auto) if (await CaSaveNewAsync(g)) ok++;
                    _dq.TryEnqueue(() => { Toast($"已加入 {ok} 款"); _ = LgRefresh(); });
                });
            },
        };
        return page;
    }

    private void CaPaintBatch(CanvasDrawingSession ds, CaBatch b, CaFocus f)
    {
        var order = CaBatchOrder(b);
        int auto = b.Games.Count(x => x.State == "auto");
        float y0 = CaTop, rh = 140;
        int vis = (int)((CaBottom - y0 - 32) / rh);
        int top = Math.Max(0, f.Sel - vis + 1);
        float y = y0;
        // 要处理的（待确认 / 没找到）一张卡，「已自动认出」单独一张卡
        if (order.Count > 0 && top < order.Count)
        {
            int n = Math.Min(order.Count - top, vis - 1);
            if (n > 0)
            {
                ScCard(ds, CaX, y, CaW, rh * n);
                for (int k = 0; k < n; k++)
                {
                    int i = top + k;
                    var g = order[i];
                    float ry = y + k * rh, cy = ry + rh / 2;
                    if (k > 0) ds.FillRectangle(CaX + 30, ry - 1, CaW - 60, 2, RsLine);
                    CaArtSlot(ds, g.Res?.Top?.C.Thumb, CaX + 34, ry + 17, 71, 106, 10);
                    CaText(ds, g.Clue?.FolderName ?? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(g.Path) ?? g.Path), CaX + 130, ry + 24, 1100, 50, 34, RmInk, wrap: false);
                    string sub = g.Failed ? g.StepText.FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "" : g.Res?.Top is { } t2 ? $"{t2.C.Name} · {t2.Score}" : "";
                    if (sub.Length > 0) CaText(ds, sub, CaX + 130, ry + 78, 1100, 40, 26, RsSub, wrap: false);
                    CaChevron(ds, CaX + CaW - 50, cy);
                    bool none = g.Failed || g.State == "none";
                    CaChip(ds, none ? "没找到" : "待确认", CaX + CaW - 96, cy, none ? 3 : 2);
                    if (f.Sel == i) RaFocusRect(ds, CaX, ry, CaW, rh, k == 0 || k == n - 1 ? 30 : 12);
                }
                y += rh * n + 32;
            }
        }
        // 已自动认出 N 款
        ScCard(ds, CaX, y, CaW, 120);
        RsGlyph(ds, "stack", CaX + 62, y + 60, RmInk, 0.9f);
        CaText(ds, b.Busy && b.Games.Count > 0 ? $"已自动认出 · 还在识别第 {Math.Min(b.Done + 1, b.Games.Count)} 款" : "已自动认出", CaX + 116, y + 36, 900, 48, 36, RmInk, wrap: false);
        CaText(ds, $"{auto} 款", CaX + 1000, y + 39, CaW - 1100, 42, 30, RsSub, wrap: false, right: true);
        CaChevron(ds, CaX + CaW - 50, y + 60);
        if (f.Sel == order.Count) RaFocusRect(ds, CaX, y, CaW, 120, 30);
        if (b.Busy) After(300, CaRepaint);
    }

    // ================================================================ 保存

    private void CaSaveNew(CaGame g, bool quiet) => _ = Task.Run(async () =>
    {
        bool ok = await CaSaveNewAsync(g);
        if (!quiet) _dq.TryEnqueue(() => { Toast(ok ? $"已添加：{g.Title}" : $"「{g.Title}」没有加上"); _ = LgRefresh(); });
    });

    private JsonObject CaArtJson(CaGame g)
    {
        var art = new JsonObject();
        foreach (var (kind, _, _) in LocalScrape.Kinds)
            if (g.ArtUrl(kind) is { } url) art[kind] = url;
        return art;
    }

    private async Task<bool> CaSaveNewAsync(CaGame g)
    {
        try
        {
            string exe = g.Clue?.MainExe ?? g.Path;
            var game = new JsonObject
            {
                ["id"] = null, ["name"] = g.Title, ["exe"] = exe, ["steam"] = g.Steam,
                ["sgdb"] = g.Got?.Ids.GetValueOrDefault("sgdb"), ["steamAppId"] = g.Got?.Ids.GetValueOrDefault("steam"), ["art"] = CaArtJson(g),
                ["collections"] = new JsonArray(), ["newCollections"] = new JsonArray(),
            };
            _agent ??= new AgentClient();
            var saved = await _agent.CallLong("local_games_save", 180, game) as JsonObject;
            if (Str(saved?["id"]) is { Length: > 0 } id) _dq.TryEnqueue(() => CaWriteMeta(id, g, keepManual: false));
            return saved != null;
        }
        catch (Exception ex) { Log.Warn($"add game save: {ex.Message}"); return false; }
    }

    /// <summary>资料、每项来源、各库编号写进 game-meta.json（手动改过的字段默认不动）。</summary>
    private void CaWriteMeta(string id, CaGame g, bool keepManual)
    {
        if (g.Got == null) return;
        var all = RwMetaAll();
        var cur = all.TryGetValue(id, out var c) ? new Dictionary<string, string>(c) : new Dictionary<string, string>();
        var manual = (cur.TryGetValue(RwManualKey, out var mk) ? mk.Split(',', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>()).ToHashSet();
        foreach (var (key, (v, src)) in g.Got.Fields)
        {
            if (key == "title") continue;                 // 名称存在游戏本身上
            if (keepManual && manual.Contains(key)) continue;
            cur[key] = v;
            cur["_src_" + key] = src;
        }
        foreach (var (src, val) in g.Got.Ids) cur[LocalScrape.IdKey(src)] = val;
        all[id] = cur;
        try { File.WriteAllText(RwMetaPath, JsonSerializer.Serialize(all, RwMetaJson.Default.DictionaryStringDictionaryStringString)); }
        catch (Exception ex) { Log.Warn($"game meta save: {ex.Message}"); }
    }

    // ================================================================ 重新识别（编辑 › 重新识别，本地游戏 / 文件夹游戏）

    private void CaRescrape(LibraryItem item)
    {
        string? exe = item.LocalExePath ?? item.ExePath;
        if (exe == null || !File.Exists(exe)) { Cue(Sfx.Bump); Toast("找不到这款游戏的程序"); return; }
        var g = new CaGame { Path = exe, Edit = item, Name = item.Title };
        Cue(Sfx.Activate);
        RsPush(CaIdentifyPage(g));
        var meta = RwMetaOf(item);
        LsCand? known = meta.TryGetValue("_vndb", out var v) ? new LsCand { Source = "vndb", Id = v }
            : meta.TryGetValue("_steam", out var s) ? new LsCand { Source = "steam", Id = s }
            : meta.TryGetValue("_sgdb", out var sg) ? new LsCand { Source = "sgdb", Id = sg } : null;
        _ = Task.Run(async () =>
        {
            if (known == null) { await CaRun(g, single: true); return; }
            // 记着编号：直接从第 5 步开始
            g.Busy = true;
            try
            {
                g.Clue = await Task.Run(() => LocalScrape.Collect(exe));
                for (int i = 0; i < 4; i++) g.StepText[i] = i == 3 ? $"已记编号 {LocalScrape.SourceName(known.Source)} {known.Id}" : "跳过";
                g.Step = 4;
                await CaFetch(g, known);
                if (known.Name.Length == 0) known.Name = g.Got?.Fields.GetValueOrDefault("original").V ?? g.Got?.Fields.GetValueOrDefault("title").V ?? known.Id;
            }
            catch (Exception ex) { Log.Warn($"rescrape: {ex.Message}"); g.Failed = true; }
            finally { g.Busy = false; CaRepaint(); }
            if (g.Failed) return;
            _dq.TryEnqueue(() => { if (_rs is { } rs && rs.Stack.Count > 0 && rs.Stack[^1].Title == "正在识别") CaReplace(CaConfirmPage(g)); });
        });
    }

    /// <summary>重新识别的 Y ✓：图写进本地游戏（一次存五种），资料写进 game-meta。文件夹里还没加进来的游戏走添加。</summary>
    private void CaApplyEdit(CaGame g)
    {
        if (g.Edit is not { } item || g.Got == null) return;
        var local = LgGames().FirstOrDefault(x => Str(x["id"]) == item.Id);
        if (local == null) { CaSaveNew(g, quiet: false); return; }
        var d = AgDraftOf(local);
        var game = new JsonObject
        {
            ["id"] = d.Id, ["name"] = d.Name.Trim(), ["exe"] = d.Exe, ["steam"] = d.Steam,
            ["sgdb"] = g.Got.Ids.GetValueOrDefault("sgdb") ?? d.Sgdb, ["steamAppId"] = g.Got.Ids.GetValueOrDefault("steam") ?? d.SteamAppId, ["art"] = CaArtJson(g),
            ["collections"] = new JsonArray(d.Collections.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["newCollections"] = new JsonArray(d.NewCollections.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
        };
        CaWriteMeta(item.Id, g, keepManual: true);
        RwApplyMeta(item);
        string title = item.Title;
        _ = Task.Run(async () =>
        {
            try { _agent ??= new AgentClient(); await _agent.CallLong("local_games_save", 180, game); _dq.TryEnqueue(() => { Toast($"「{title}」已重新识别，图片在后台换上"); _ = LgRefresh(); }); }
            catch (Exception ex) { _dq.TryEnqueue(() => Toast($"「{title}」没有存上：{ex.Message}")); }
        });
    }

    // ================================================================ 小部件

    private void CaArtSlot(CanvasDrawingSession ds, string? url, float x, float y, float w, float h, float r, bool contain = false)
    {
        var dev = ds.Device;
        using var rr = CanvasGeometry.CreateRoundedRectangle(dev, x, y, w, h, r, r);
        RsSoftShadow(ds, x, y + 6, w, h, r, 10, 0.16f);
        using (var ph = new CanvasLinearGradientBrush(dev, Ck(Color.FromArgb(255, 0xEC, 0xED, 0xF1)), Ck(Color.FromArgb(255, 0xD9, 0xDA, 0xE0))) { StartPoint = new Vector2(x, y), EndPoint = new Vector2(x + w, y + h) })
            ds.FillGeometry(rr, ph);
        if (AgBitmapOf(url) is not { } bmp) return;
        double bw = bmp.Size.Width, bh = bmp.Size.Height;
        if (bw <= 0 || bh <= 0) return;
        // 比例和格子差不多（±3 %）就铺满；不一样就按原比例放进去（两边是底色），不裁图
        bool fits = !contain && Math.Abs(bw / bh - w / h) / (w / h) < 0.03;
        using (ds.CreateLayer(1, rr)) ScDrawImage(ds, bmp, x, y, w, h, contain: !fits);
    }

    private static void CaText(CanvasDrawingSession ds, string text, float x, float y, float w, float h, float size, Color ink, bool wrap, bool right = false)
    {
        using var f = new CanvasTextFormat
        {
            FontFamily = RmFont(text), FontSize = size, FontWeight = RsWt(text, 500),
            WordWrapping = wrap ? CanvasWordWrapping.Wrap : CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
            HorizontalAlignment = right ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left,
        };
        ds.DrawText(text, new Windows.Foundation.Rect(x, y, Math.Max(1, w), h), ink, f);
    }

    /// <summary>小胶囊，右边对齐到 right：tone 0 灰、1 绿（自动 / 标准尺寸）、2 黄（待确认 / 尺寸不符）、3 红（没找到）。返回宽度。</summary>
    private float CaChip(CanvasDrawingSession ds, string text, float right, float cy, int tone)
    {
        float w = CaChipWidth(ds, text);
        CaChipAt(ds, text, right - w, cy, w, tone);
        return w;
    }

    private float CaChipLeft(CanvasDrawingSession ds, string text, float x, float cy, int tone)
    {
        float w = CaChipWidth(ds, text);
        CaChipAt(ds, text, x, cy, w, tone);
        return w;
    }

    private static float CaChipWidth(CanvasDrawingSession ds, string text)
    {
        using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 22, WordWrapping = CanvasWordWrapping.NoWrap };
        using var lay = new CanvasTextLayout(ds.Device, text, f, 1000, 40);
        return (float)lay.LayoutBounds.Width + 32;
    }

    private static void CaChipAt(CanvasDrawingSession ds, string text, float x, float cy, float w, int tone)
    {
        var (bg, ink) = tone switch
        {
            1 => (Color.FromArgb(255, 0xE1, 0xF4, 0xEA), Color.FromArgb(255, 0x18, 0x79, 0x4A)),
            2 => (Color.FromArgb(255, 0xFF, 0xF1, 0xD6), Color.FromArgb(255, 0x8A, 0x5A, 0x00)),
            3 => (Color.FromArgb(255, 0xFF, 0xE3, 0xE3), Color.FromArgb(255, 0xB4, 0x20, 0x20)),
            _ => (Color.FromArgb(255, 0xE9, 0xE9, 0xEE), Color.FromArgb(255, 0x5B, 0x5B, 0x66)),
        };
        float h = 40;
        ds.FillRoundedRectangle(x, cy - h / 2, w, h, h / 2, h / 2, Ck(bg));
        using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 22, HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
        ds.DrawText(text, new Windows.Foundation.Rect(x, cy - h / 2, w, h), ink, f);
    }

    private static void CaChevron(CanvasDrawingSession ds, float cx, float cy)
    {
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx - 7, cy - 12); pb.AddLine(cx + 9, cy); pb.AddLine(cx - 7, cy + 12); pb.EndFigure(CanvasFigureLoop.Closed);
        using var tri = CanvasGeometry.CreatePath(pb);
        ds.FillGeometry(tri, RmInk);
    }

    private static void CaToggle(CanvasDrawingSession ds, float x, float cy, bool on)
    {
        float w = 116, h = 64;
        if (on) using (var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(x, cy), EndPoint = new Vector2(x + w, cy) }) ds.FillRoundedRectangle(x, cy - h / 2, w, h, h / 2, h / 2, br);
        else ds.FillRoundedRectangle(x, cy - h / 2, w, h, h / 2, h / 2, Ck(Color.FromArgb(255, 0xDE, 0xDE, 0xE3)));
        ds.FillCircle(on ? x + w - h / 2 : x + h / 2, cy, h / 2 - 7, Color.FromArgb(255, 0xFF, 0xFF, 0xFF));
    }

    private static void CaSearchGlyph(CanvasDrawingSession ds, float cx, float cy)
    {
        ds.DrawCircle(cx - 5, cy - 5, 15, RmInk, 6);
        ds.DrawLine(cx + 6, cy + 6, cx + 20, cy + 20, RmInk, 7, RwRoundStroke);
    }
}
