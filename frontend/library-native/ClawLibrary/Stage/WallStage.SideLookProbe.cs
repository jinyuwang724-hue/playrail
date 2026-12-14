// 右上下拉面板外观自测（--state=recsidelook，只读）：亮色、暗色各打开一次拍一张，然后关上。不改任何开关和数值；暗色模式最后改回原值。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>12-11 实验：右顶栏胶囊本身直接画成快捷面板的大小（--state=recbigcap）。</summary>
    internal static bool RwBigCap;
    internal static Microsoft.UI.Composition.Visual? RwBigCapSrc;
    internal static float RwBigCapBlurDp;
    /// <summary>成就小面板和右上圆按钮提到大玻璃上面（12-11 jinyu 否了：要它们留在底下透出来），默认关。</summary>
    internal static bool RwBigCapLiftUi;
    /// <summary>快捷面板开着：胶囊只画玻璃，时间 / 电量 / Wi-Fi 那一行由面板自己画（能聚焦）。</summary>
    internal static bool RwBigCapBare;

    internal async Task RecBigCapAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                Microsoft.UI.Composition.ContainerVisual? top = null;
                var lifted = new List<(List<Microsoft.UI.Composition.Visual> Group, Microsoft.UI.Composition.ContainerVisual Parent, Microsoft.UI.Composition.Visual? Prev)>();
                if (_cs?.Page is { Rw: { } rwb } pgb)
                {
                    // 12-11 jinyu「得把右顶栏提到最顶层去看」：胶囊和它的焦点框挪到整个首页最上面（卡片之上），玻璃取整页画面（含卡片）
                    top = G.Container(relative: false);
                    top.Size = new System.Numerics.Vector2(CsW, CsH);
                    _cs.Root.Children.InsertAtTop(top);
                    foreach (var v in new Microsoft.UI.Composition.Visual[] { rwb.PanelR, rwb.RGlow, rwb.RLine, rwb.RRim }) { (v.Parent as Microsoft.UI.Composition.ContainerVisual)?.Children.Remove(v); top.Children.InsertAtTop(v); }
                    RwBigCapSrc = pgb.Root;
                    // 12-11 jinyu「要记得显示成就，icon」：成就小面板和右上那排圆按钮（连同各自的玻璃底）再提到胶囊上面，不被模糊
                    var up = new List<Microsoft.UI.Composition.SpriteVisual>();
                    if (RwBigCapLiftUi) {
                    if (_ri.TryGetValue(pgb, out var ri)) up.Add(ri.Ach);
                    if (_cg.TryGetValue(pgb, out var cg)) up.AddRange(new[] { cg.Dl, cg.Dice, cg.Sort, cg.Filter });
                    }
                    foreach (var v in up)
                    {
                        if (v.Parent is not Microsoft.UI.Composition.ContainerVisual par) continue;
                        var mine = new HashSet<Microsoft.UI.Composition.Visual> { v };
                        if (_glass.TryGetValue(v, out var gl)) { mine.Add(gl.Wall); mine.Add(gl.Video); if (gl.Live != null) mine.Add(gl.Live.Root); if (gl.Fading != null) mine.Add(gl.Fading); }
                        var kids = par.Children.ToList();
                        var group = kids.Where(mine.Contains).ToList();
                        int first = kids.IndexOf(group[0]);
                        Microsoft.UI.Composition.Visual? prev = null;
                        for (int i = first - 1; i >= 0; i--) if (!mine.Contains(kids[i])) { prev = kids[i]; break; }
                        foreach (var x in group) { par.Children.Remove(x); top.Children.InsertAtTop(x); }
                        lifted.Add((group, par, prev));
                    }
                }
                RwBigCap = true;
                // 12-11 jinyu「单独展示一下 +2 +4 +6」：同一块胶囊按几档额外模糊各拍一张
                foreach (float xb in new[] { 2f, 4f, 6f })
                {
                    RwBigCapBlurDp = xb;
                    if (_cs?.Page is { Rw: not null } pg) RwPaintPanels(pg);
                    await Task.Delay(1500);
                    var r = new FrameRecorder { Full = true };
                    if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recbigcap {dark} blur {xb}: {await r.StopAndSaveAsync(Path.Combine(dir, "bigcap-" + (dark ? "dark" : "light") + "-b" + xb), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                }
                RwBigCapBlurDp = 0;
                RwBigCap = false;
                RwBigCapSrc = null;
                for (int k = 0; k < lifted.Count; k++)
                {
                    var (group, par, prev) = lifted[k];
                    var after = prev;
                    foreach (var x in group)
                    {
                        top?.Children.Remove(x);
                        if (x.Parent != null) continue; if (after == null) par.Children.InsertAtBottom(x); else if (after.Parent == par) par.Children.InsertAbove(x, after); else par.Children.InsertAtTop(x);
                        after = x;
                    }
                }
                if (_cs?.Page is { Rw: { } rwr })
                {
                    Microsoft.UI.Composition.Visual after = rwr.PanelL;
                    foreach (var v in new Microsoft.UI.Composition.Visual[] { rwr.PanelR, rwr.RGlow, rwr.RLine, rwr.RRim }) { (v.Parent as Microsoft.UI.Composition.ContainerVisual)?.Children.Remove(v); rwr.Ui.Children.InsertAbove(v, after); after = v; }
                }
                if (_cs?.Page is { Rw: not null } pg2) RwPaintPanels(pg2);
                if (top != null) { _cs?.Root.Children.Remove(top); top.Dispose(); }
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recbigcap", ex); }
        RwBigCap = false;
        RwBigCapSrc = null;
        ApplyCocoonDark(was);
        Log.Info("recbigcap done");
    }

    /// <summary>12-12 封面管理 › 背景截图（--state=recart）：挑一款有动态背景的 Steam 游戏，亮 / 暗各拍一张，帧存 rec/art-{light|dark}。</summary>
    /// <summary>
    /// --state=recuse（12-12 jinyu「你实际去使用一下」）：在封面管理里像人一样用一遍——背景页等自动搜索、选一张动图、
    /// 转码中途换另一张、等它转好；竖封面页换一张、关掉看首页卡面；最后恢复原来的竖封面和背景。每步拍一张 rec/use-*。
    /// </summary>
    /// <summary>--state=recsys：打开系统页，等更新检查完，焦点挪到「更新」下第一行，截图（12-13 更新直接列在系统页）。</summary>
    internal async Task RecSysAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "sys";
        OpenSystem();
        await Task.Delay(1500);
        for (int i = 0; i < 60; i++)
        {
            await SyRefresh();
            var u = _syView?["vendorUpdates"] as System.Text.Json.Nodes.JsonObject;
            string st = u?["state"]?.ToString() ?? "";
            if (st is "done" or "partial" or "error") break;
            await Task.Delay(2000);
        }
        int at = _syRows.FindIndex(r => r.Section && r.Title == "更新");
        Log.Info("recsys rows: " + string.Join(" | ", _syRows.Skip(Math.Max(0, at)).Select(r => (r.Section ? "#" : "") + r.Title + (string.IsNullOrEmpty(r.Value) ? "" : " = " + r.Value))));
        if (at >= 0) { _cpZone = 1; _syFocus = at + 1; _syScrollY = float.NaN; PaintSy(); }
        await Task.Delay(1200);
        await Shot("sys-updates");
        if (at >= 0 && at + 4 < _syRows.Count) { _syFocus = at + 4; PaintSy(); await Task.Delay(1000); await Shot("sys-updates-2"); }
        Log.Info("recsys done");
    }

    /// <summary>
    /// --state=recgfx（12-13 jinyu 让我实际走一遍显卡驱动更新）：系统页里像用户那样选中「Intel Graphics 驱动」按 A，
    /// 之后每秒记一次这一行和状态卡的文字、UI 线程有没有卡（两次记录的间隔），下载每 20 s、安装每 4 s 截一张，到装完或 40 分钟。
    /// </summary>
    internal async Task RecGfxAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        int shot = 0;
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "sys";
        OpenSystem();
        await Task.Delay(1500);
        for (int i = 0; i < 60; i++)
        {
            await SyRefresh();
            string st = (_syView?["vendorUpdates"] as System.Text.Json.Nodes.JsonObject)?["state"]?.ToString() ?? "";
            if (st is "done" or "partial" or "error") break;
            await Task.Delay(2000);
        }
        int at = _syRows.FindIndex(r => r.Title == "Intel Graphics 驱动");
        if (at < 0) { Log.Info("recgfx: no graphics row"); return; }
        _cpZone = 1; _syFocus = at; _syScrollY = float.NaN; PaintSy();
        await Task.Delay(1000);
        await Shot($"gfx-{shot++:00}-before");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log.Info("recgfx press");
        CpActivate();
        long last = sw.ElapsedMilliseconds, nextShot = 0;
        string lastLine = "";
        while (sw.Elapsed.TotalMinutes < 40)
        {
            await Task.Delay(1000);
            long now = sw.ElapsedMilliseconds, gap = now - last - 1000;
            last = now;
            var row = _syRows.FirstOrDefault(r => r.Title == "Intel Graphics 驱动");
            var head = _syRows.FirstOrDefault(r => r.Buttons != null);
            string line = $"{row?.Value} | {head?.Title} / {head?.Value}";
            if (line != lastLine || gap > 200) Log.Info($"recgfx {now / 1000.0:0.0}s{(gap > 200 ? $" STALL {gap} ms" : "")}: {line}");
            lastLine = line;
            bool installing = row?.Value.StartsWith("安装") == true || row?.Value.StartsWith("校验") == true;
            if (now >= nextShot) { await Shot($"gfx-{shot++:00}-{now / 1000}s"); nextShot = now + (installing ? 4000 : 20000); }
            if (row == null || row.Value is "已更新" or "重启后生效" || row.Value.StartsWith("失败")) { await Task.Delay(3000); await Shot($"gfx-{shot++:00}-end"); break; }
        }
        Log.Info($"recgfx done after {sw.Elapsed.TotalSeconds:0} s");
    }

    /// <summary>
    /// --state=recupd：改进后的复测（12-13）。NPU 驱动用「只下载 + 校验、不安装」跑一遍：按下 0.3 s 截图（应是「准备中…」）、
    /// 下载中截两张（细进度条）；记 cp paint 耗时。然后假装 GPU 设备没了（记一条 0x887A0005），看游戏库会不会自己重开回到「更新」。
    /// </summary>
    internal async Task RecUpdAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "sys";
        OpenSystem();
        await Task.Delay(1500);
        for (int i = 0; i < 60; i++)
        {
            await SyRefresh();
            string st = (_syView?["vendorUpdates"] as System.Text.Json.Nodes.JsonObject)?["state"]?.ToString() ?? "";
            if (st is "done" or "partial" or "error") break;
            await Task.Delay(2000);
        }
        var items = (_syView?["vendorUpdates"]?["items"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>().ToList() ?? new();
        var npu = items.FirstOrDefault(i => i["title"]?.ToString() == "Intel NPU 驱动");
        if (npu == null) { Log.Info("recupd: no NPU row"); return; }
        string id = npu["id"]!.ToString();
        int at = _syRows.FindIndex(r => r.Title == "Intel NPU 驱动");
        _cpZone = 1; _syFocus = at; _syScrollY = float.NaN; PaintSy();
        await Task.Delay(800);
        Log.Info("recupd press (dry run)");
        _syStarting[id] = NowMs; BuildSyRows(); PaintSy();
        _ = SyRun("install_updates", _ => "开始更新Intel NPU 驱动", new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(id)), System.Text.Json.Nodes.JsonValue.Create(true));
        await Task.Delay(300);
        await Shot("upd-0-pressed");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int shots = 0;
        string last = "";
        while (sw.Elapsed.TotalSeconds < 120)
        {
            await Task.Delay(500);
            var row = _syRows.FirstOrDefault(r => r.Title == "Intel NPU 驱动");
            string line = $"{row?.Value} p={row?.Progress:0.00}";
            if (line != last) Log.Info($"recupd {sw.Elapsed.TotalSeconds:0.0}s: {line}");
            last = line;
            if (row?.Progress is > 0.3 && shots == 0) { shots++; await Shot("upd-1-download"); }
            if (row?.Progress is > 0.7 && shots == 1) { shots++; await Shot("upd-2-download"); }
            if (row != null && row.Progress < 0 && sw.Elapsed.TotalSeconds > 5 && !(row.Value.StartsWith("准备") || row.Value.StartsWith("下载") || row.Value.StartsWith("校验"))) break;
        }
        await Shot("upd-3-after");
        Log.Info("recupd: simulating GPU device loss");
        Log.Error("probe gpu loss", new System.Runtime.InteropServices.COMException("probe", unchecked((int)0x887A0005)));
    }

    /// <summary>
    /// --state=recflow（12-14 jinyu 的更新流程：下载 → 安装 → 转圈 → 勾 → 消失 → 更新记录）：系统页里像用户那样
    /// 选中「Intel Bluetooth 驱动」按 A 下载，下载完再按 A 安装（真装，蓝牙会断几秒），每秒记一行状态和 UI 有没有卡，
    /// 每一步截一张 rec/flow-*，最后切到「更新记录」再截一张。
    /// </summary>
    internal async Task RecFlowAsync()
    {
        await Task.Delay(3000);
        string Target = "";
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "sys";
        OpenSystem();
        await Task.Delay(1500);
        for (int i = 0; i < 60; i++)
        {
            await SyRefresh();
            string st = (_syView?["vendorUpdates"] as System.Text.Json.Nodes.JsonObject)?["state"]?.ToString() ?? "";
            if (st is "done" or "partial" or "error") break;
            await Task.Delay(2000);
        }
        // 第一项可以下载或安装的 Intel 驱动（12-14 蓝牙已装好，复测用 Wi-Fi）
        Target = _syRows.FirstOrDefault(r => r.Title.StartsWith("Intel") && r.Pill is "下载" or "安装")?.Title ?? "";
        // 只在「更新」里找：「更新记录」里有同名的历史行
        int Find() { int end = _syRows.FindIndex(r => r.Section && r.Title == "更新记录"); int at = _syRows.FindIndex(r => r.Title == Target); return end >= 0 && at > end ? -1 : at; }
        if (Target == "" || Find() < 0) { Log.Info("recflow: no target row"); return; }
        Log.Info("recflow target " + Target);
        void Focus() { int at = Find(); if (at >= 0) { _cpZone = 1; _syFocus = at; _syScrollY = float.NaN; PaintSy(); } }
        Focus();
        await Task.Delay(1000);
        await Shot("flow-0-before");
        var row0 = _syRows[Find()];
        if (row0.Pill == "下载") { Log.Info("recflow press 下载"); CpActivate(); }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long last = 0, lastLog = 0;
        string lastLine = "";
        bool ringShot = false, dlShot = false, spinShot = false, checkShot = false, installPressed = false;
        while (sw.Elapsed.TotalMinutes < 45)
        {
            await Task.Delay(1000);
            long now = sw.ElapsedMilliseconds, gap = now - last - 1000;
            last = now;
            int at = Find();
            var row = at >= 0 ? _syRows[at] : null;
            var head = _syRows.FirstOrDefault(r => r.Buttons != null);
            string line = row == null ? "(gone)" : $"pill={row.Pill} ring={row.Ring:0.00} spin={row.Spin} check={row.Check} note={row.Note} bad={row.NoteBad}";
            line += $" | {head?.Title} / {head?.Value} [{string.Join(",", head?.Buttons ?? Array.Empty<string>())}]";
            string key = System.Text.RegularExpressions.Regex.Replace(line, @"ring=[0-9.]+", "ring");   // 环的进度只每 5 秒记一次
            if (key != lastLine || gap > 200 || now - lastLog > 5000)
            {
                Log.Info($"recflow {now / 1000.0:0.0}s{(gap > 200 ? $" STALL {gap} ms" : "")}: {line}");
                lastLog = now;
            }
            lastLine = key;
            if (row?.Ring > 0.3 && !ringShot) { ringShot = true; await Shot("flow-1-ring"); }
            if (row?.Pill == "安装" && !installPressed)
            {
                if (!dlShot) { dlShot = true; Focus(); await Task.Delay(600); await Shot("flow-2-downloaded"); }
                Focus(); await Task.Delay(400);
                Log.Info("recflow press 安装");
                installPressed = true;
                CpActivate();
                await Task.Delay(400);
                await Shot("flow-3-pressed");
                continue;
            }
            if (row?.Spin == true && installPressed && !spinShot) { spinShot = true; await Shot("flow-4-installing"); }
            if (row?.Check == true && !checkShot) { checkShot = true; await Shot("flow-5-check"); }
            if (row?.NoteBad == true) { Log.Info("recflow failed: " + row.Note); await Shot("flow-9-failed"); break; }
            if (row == null && installPressed) { await Task.Delay(800); await Shot("flow-6-gone"); break; }
        }
        Log.Info($"recflow end after {sw.Elapsed.TotalSeconds:0} s");
        int hs = _syRows.FindIndex(r => r.Section && r.Title == "更新记录");
        if (hs >= 0 && hs + 1 < _syRows.Count) { _cpZone = 1; _syFocus = hs + 1; _syScrollY = float.NaN; PaintSy(); await Task.Delay(1200); await Shot("flow-7-history"); }
        Log.Info("recflow done");
    }

    internal async Task RecUseAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        try
        {
            if (_cs?.Page is not { } p) { Log.Info("recuse: no page"); return; }
            var item = p.Items.FirstOrDefault(x => x.Platform == "steam" && x.Id == "1938090") ?? p.Items.FirstOrDefault(x => x.Platform == "steam");
            if (item == null) { Log.Info("recuse: no steam game"); return; }
            string id = item.Id;
            string? grid = _steamUser == null ? null : new[] { ".png", ".jpg" }.Select(e => Path.Combine(_steamUser, "config", "grid", id + "p" + e)).FirstOrDefault(File.Exists);
            string? backup = null;
            if (grid != null) { backup = Path.Combine(dir, "use-backup-p" + Path.GetExtension(grid)); File.Copy(grid, backup, true); }
            var oldPick = ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, id);
            Log.Info($"recuse start {id} {item.Title}: grid p {grid ?? "none"}, hero pick {oldPick ?? "auto"}");
            // 选中这款（首页焦点挪过去），再开封面管理
            int at = p.Items.IndexOf(item);
            if (at >= 0 && p.Sel != at && p.Tab == 0) { p.Prev = p.Sel; p.Sel = at; p.Ai = at; p.InRecent = false; CsLayoutRow(p, animate: false); CsNoteSpot(); await Task.Delay(2500); }
            RsOpen(item, p, RsEditPage(item, p)); await Task.Delay(1000);
            var art = RaPage(item);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            RsPush(art); await Task.Delay(300);
            art.Tab?.Invoke(2); RsPaintSoon();
            await Shot("use-0-opening");
            await Task.Delay(12000);
            await Shot("use-1-hero");
            // 选第 2 张动图，转码中途换成第 4 张
            art.Move?.Invoke(Direction.Right); art.Move?.Invoke(Direction.Right); RsPaintSoon(); await Task.Delay(500);
            art.Activate?.Invoke(); RsPaintSoon();
            var pick1 = ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, id);
            await Task.Delay(1500);
            await Shot("use-2-saving");
            art.Move?.Invoke(Direction.Down); RsPaintSoon(); await Task.Delay(500);
            art.Activate?.Invoke(); RsPaintSoon();
            var pick2 = ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, id);
            sw.Restart();
            Log.Info($"recuse hero pick {pick1} then switched to {pick2}");
            while (sw.Elapsed.TotalSeconds < 180 && ClawLibrary.Data.AnimatedCovers.HeroCached(item.Platform, id) == null) { MarkInput(); await Task.Delay(500); }
            Log.Info($"recuse hero ready {ClawLibrary.Data.AnimatedCovers.HeroSrc(item.Platform, id)} after {sw.ElapsedMilliseconds} ms (wanted {pick2})");
            await Task.Delay(2000);
            await Shot("use-3-hero-done");
            // 竖封面：换第 2 张
            string kitP = Path.Combine(ArtDirectory(id), "p.jpg");
            var kitT0 = File.Exists(kitP) ? File.GetLastWriteTimeUtc(kitP) : DateTime.MinValue;
            art.Tab?.Invoke(-2); RsPaintSoon(); await Task.Delay(2500);
            await Shot("use-4-portrait");
            art.Move?.Invoke(Direction.Right); RsPaintSoon(); await Task.Delay(500);
            art.Activate?.Invoke(); RsPaintSoon();
            sw.Restart();
            await Task.Delay(800);
            await Shot("use-5-p-saving");
            while (sw.Elapsed.TotalSeconds < 60 && Path.Combine(ArtDirectory(id), "p.jpg") == kitP) { MarkInput(); await Task.Delay(300); }
            kitP = Path.Combine(ArtDirectory(id), "p.jpg");
            Log.Info($"recuse portrait kit rebuilt after {sw.ElapsedMilliseconds} ms (changed={File.Exists(kitP) && File.GetLastWriteTimeUtc(kitP) != kitT0})");
            await Task.Delay(1500);
            await Shot("use-6-p-saved");
            RsCloseAll(); await Task.Delay(2500);
            await Shot("use-7-home");
            // 恢复
            ClawLibrary.Data.AnimatedCovers.SetPick(item.Platform, id, oldPick);
            RwLoadWallpaper(p, entry: false);
            _agent ??= new ClawLibrary.Data.AgentClient();
            await _agent.CallLong("game_art_save", 180, new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["platform"] = "steam", ["title"] = item.Title },
                new System.Text.Json.Nodes.JsonObject { ["p"] = backup != null ? "file:" + backup : "" });
            var done = new TaskCompletionSource();
            RaRebuildKit(item, () => done.TrySetResult());
            await done.Task;
            await ClawLibrary.Data.AnimatedCovers.HeroAsync(item.Platform, id, null);
            RwLoadWallpaper(p, entry: false);
            await Task.Delay(3000);
            await Shot("use-8-restored");
        }
        catch (Exception ex) { Log.Error("recuse", ex); }
        RsCloseAll(instant: true);
        Log.Info("recuse done");
    }

    internal async Task RecArtAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                if (_cs?.Page is not { } p) break;
                var item = p.Items.FirstOrDefault(x => x.Platform == "steam" && x.Id == "1938090") ?? p.Items.FirstOrDefault(x => x.Platform == "steam" && ClawLibrary.Data.AnimatedCovers.HeroCached(x.Platform, x.Id) != null);
                if (item != null) await ClawLibrary.Data.AnimatedCovers.HeroAsync(item.Platform, item.Id, null);
                if (item == null) { Log.Info("recart: no animated game"); break; }
                RsOpen(item, p, RsEditPage(item, p)); await Task.Delay(1200);
                var art = RaPage(item);
                RsPush(art); await Task.Delay(1200);
                art.Tab?.Invoke(2); RsPaintSoon();
                MarkInput();
                await Task.Delay(14000);
                MarkInput();
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, "art-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp()); }
                if (!dark)
                {
                    // 选另一张动图：看转圈和立即生效，拍完恢复原来的选择
                    var old = ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, item.Id);
                    art.Move?.Invoke(Direction.Right); art.Move?.Invoke(Direction.Right); RsPaintSoon();
                    await Task.Delay(400);
                    art.Activate?.Invoke(); RsPaintSoon();
                    await Task.Delay(700);
                    var r2 = new FrameRecorder { Full = true };
                    if (r2.Start(HostWindow)) { await Task.Delay(250); await r2.StopAndSaveAsync(Path.Combine(dir, "art-saving"), System.Diagnostics.Stopwatch.GetTimestamp()); }
                    await Task.Delay(12000);
                    var r3 = new FrameRecorder { Full = true };
                    if (r3.Start(HostWindow)) { await Task.Delay(250); await r3.StopAndSaveAsync(Path.Combine(dir, "art-saved"), System.Diagnostics.Stopwatch.GetTimestamp()); }
                    Log.Info($"recart pick {old} -> {ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, item.Id)}");
                    ClawLibrary.Data.AnimatedCovers.SetPick(item.Platform, item.Id, old);
                    await ClawLibrary.Data.AnimatedCovers.HeroAsync(item.Platform, item.Id, null);
                }
                RsCloseAll(instant: true);
                await Task.Delay(800);
            }
        }
        catch (Exception ex) { Log.Error("recart", ex); }
        RsCloseAll(instant: true);
        ApplyCocoonDark(was);
        Log.Info("recart done");
    }

    /// <summary>12-12 电量图标逐个状态截图（--state=recbattery）：亮 / 暗各一遍，帧存 rec/bat-{light|dark}-{名字}。</summary>
    internal async Task RecBatteryAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        var states = new (string N, ClawLibrary.Data.BatteryState B)[]
        {
            ("100", new(true, 100, false, false)), ("80", new(true, 80, false, false)), ("55", new(true, 55, false, false)), ("35", new(true, 35, false, false)),
            ("20", new(true, 20, false, false)), ("9", new(true, 9, false, false)), ("0", new(true, 0, false, false)),
            ("chg45", new(true, 45, true, true)), ("chg90", new(true, 90, true, true)), ("full", new(true, 100, false, true)),
            ("hold80", new(true, 80, false, true)), ("ac", new(false, 0, false, true)),
        };
        try
        {
            // 屏幕熄了也能拍：离屏把右上胶囊的内容（Wi-Fi · 电量 · 时间）画到一张图上，背景用一亮一暗两种
            if (_cs?.Page is { Rw: { } rw })
            {
                var dev = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
                foreach (bool dark in new[] { false, true })
                    foreach (var (n, b) in states)
                    {
                        RbOverride = b;
                        using var rt = new Microsoft.Graphics.Canvas.CanvasRenderTarget(dev, 300, 112, 192);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            using var bg = dark
                                ? new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(dev, Windows.UI.Color.FromArgb(255, 0x1D, 0x2A, 0x44), Windows.UI.Color.FromArgb(255, 0x3B, 0x2E, 0x55)) { StartPoint = new(0, 0), EndPoint = new(300, 112) }
                                : new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(dev, Windows.UI.Color.FromArgb(255, 0xC9, 0xA2, 0x4A), Windows.UI.Color.FromArgb(255, 0xE9, 0xA6, 0xC3)) { StartPoint = new(0, 0), EndPoint = new(300, 112) };
                            ds.FillRectangle(0, 0, 300, 112, bg);
                            ds.FillRoundedRectangle(4, 4, 292, 104, 36, 36, Windows.UI.Color.FromArgb(46, 255, 255, 255));
                            ds.DrawRoundedRectangle(4, 4, 292, 104, 36, 36, Windows.UI.Color.FromArgb(97, 255, 255, 255), 1);
                            ds.Transform = System.Numerics.Matrix3x2.CreateTranslation(-1530, -23);
                            RwDrawRight(ds, rw, 0, "12:54", "上午", Windows.UI.Color.FromArgb(255, 0xF6, 0xF7, 0xFA));
                        }
                        Directory.CreateDirectory(dir);
                        await rt.SaveAsync(Path.Combine(dir, "batoff-" + (dark ? "dark" : "light") + "-" + n + ".png"));
                    }
            }
        }
        catch (Exception ex) { Log.Error("recbattery", ex); }
        RbOverride = null;
        ApplyCocoonDark(was);
        if (_cs?.Page is { Rw: not null } pg3) RwPaintPanels(pg3);
        Log.Info("recbattery done");
    }

    /// <summary>12-12 快捷面板开 / 关动画录屏（--state=recsideoc）：开两次、关两次，帧存 rec/oc-open1|close1|open2|close2。</summary>
    internal async Task RecSideOcAsync()
    {
        await Task.Delay(3000);
        _spDry = true;
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Rec(string name, Action act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(80);
            act();
            await Task.Delay(tail);
            Log.Info($"recsideoc {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "oc-" + name), m)} frames, max gap {r.MaxGapMs:0} ms");
        }
        try
        {
            for (int i = 1; i <= 2; i++)
            {
                await Rec("open" + i, PadRT, 700);
                await Task.Delay(800);
                await Rec("close" + i, Back, 600);
                await Task.Delay(1200);
            }
        }
        catch (Exception ex) { Log.Error("recsideoc", ex); }
        Log.Info("recsideoc done");
    }

    internal async Task RecSideLookAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                PadRT();
                await Task.Delay(1500);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recsidelook {dark}: {await r.StopAndSaveAsync(Path.Combine(dir, "sidelook-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                Back();
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recsidelook", ex); }
        ApplyCocoonDark(was);
        Log.Info("recsidelook done");
    }
}
