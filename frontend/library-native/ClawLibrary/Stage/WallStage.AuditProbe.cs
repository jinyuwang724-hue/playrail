// --state=recaudit / recauditlist（12-14 jinyu「按钮按了不生效、失败也没提示」）：全按钮巡检。
// 依次打开 性能 / 显示与声音 / 系统 / 设置，每个分类每一行像手柄那样操作一遍（走 CcActivate / CcMove / CcChromeBack，和真按键同一条路）：
//   开关：按两次（改了再改回）；下拉：选旁边一项再选回来；滑块 / 步进：挪一格再挪回；
//   动作按钮：危险的（重启、安装、恢复默认…）只记下不按，其余按一次，开了子页 / 下拉 / 确认就退回来。
// 每次操作后记：这段时间的后台调用（成功 / 失败 / 毫秒）、弹出的提示、警告日志、行的值；再从后台重新读一次，
// 看改动是不是真的生效（改了又弹回 = 后台没生效）。每行一条写进 rec/audit.jsonl。recauditlist 只列行，不按。
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private List<string>? _auditToasts;

    /// <summary>动作按钮：标题 / 值 / 胶囊里带这些字的不按（会改系统、删东西、装东西、要选文件）。</summary>
    private static readonly Regex AuditRiskyAction = new("重启|关机|睡眠|休眠|恢复|重置|安装|卸载|更新|下载|删除|清除|清空|结束|退出|禁用|注销|固件|BIOS|确认|还原|备份|导入|导出|校准|移除|断开|测试|立即|全部|重试|格式化|登录|登出|账号|密钥|浏览|选择|文件夹|添加|扫描|关闭|停止|打开|新建|复制|预设|Steam|账户|首次设置|快捷键|原版|重新载入|重启软件");
    /// <summary>开关 / 下拉：改一下就会打断巡检本身或者动到别的软件的，不碰。</summary>
    private static readonly Regex AuditRiskyChange = new("分辨率|缩放|输出设备|输入设备|手柄模式|厂商|MSI Center|Winhanced|开机|自启|启动项|首页|主页|休眠|睡眠|HDR|全屏体验|语言|^主题$|管理员");
    private static readonly HashSet<string> AuditSkipCats = new() { "开机自启", "禁用第三方软件", "更新", "更新记录" };
    private static readonly Regex AuditBadToast = new("失败|错误|没能|没有|连不上|无法|不支持|未连接|太旧|读不到|超时");

    /// <summary>12-15 全测（recauditfull）：危险的开关 / 下拉也改了再改回，安全的动作真按（要确认的按到底）；只有 AuditNever 里的不按。</summary>
    private static readonly Regex AuditNever = new("^(重启软件|退出软件|恢复默认|还原所选备份|解除 Steam 账号绑定|更换 Steam 账户|删除这个预设|重新运行首次设置|安装或更新后台|恢复原厂自动控制|恢复当前默认曲线|恢复原始核心设置|重新载入游戏库|SteamGridDB 密钥|IGDB 刮削密钥|新建预设|复制预设|添加游戏配置…|停止小黄鸭后台|打开小黄鸭原版|缩放快捷键|保存为预设)$");
    /// <summary>全测里单独测的（改了以后界面整个换掉，通用流程找不回这一行）。</summary>
    private static readonly HashSet<string> AuditSpecial = new() { "界面语言", "主题", "预览屏保" };

    /// <summary>12-16 --state=recpress：只按这些标题（rec\press.txt 第一行页面，后面每行一个标题），连 AuditNever 里的也按。</summary>
    internal static HashSet<string>? AuditPressOnly;

    internal async Task RecAuditAsync(bool press, string[]? only = null, bool full = false)
    {
        bool specialsOnly = only?.Contains("specials") == true;
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        string outPath = Path.Combine(dir, AuditPressOnly != null ? "press.jsonl" : full ? "audit-full.jsonl" : press ? (only == null ? "audit.jsonl" : "audit-" + string.Join("-", only) + ".jsonl") : "audit-list.jsonl");
        File.WriteAllText(outPath, "");
        var calls = new List<string>();
        var warns = new List<string>();
        void OnCall(string m, long ms, string? err) { lock (calls) calls.Add(err == null ? $"{m} {ms}ms" : $"{m} {ms}ms ✗ {err}"); }
        void OnWarn(string w) { lock (warns) warns.Add(w); }
        ClawLibrary.Data.AgentClient.Traced += OnCall;
        Log.Warned += OnWarn;
        _auditToasts = new List<string>();
        int count = 0;
        try
        {
            if (only?.Contains("game") == true) { try { await AuditGameConfig(); } catch (Exception ex) { Log.Warn($"recaudit game: {ex}"); } }
            if (only?.Contains("pad") == true) { try { await AuditGamepad(); } catch (Exception ex) { Log.Warn($"recaudit pad: {ex}"); } }
            foreach (var page in (only ?? new[] { "perf", "disp", "sys", "set" }).Where(x => x is "perf" or "disp" or "sys" or "set"))
            {
                try { await AuditPage(page); }
                catch (Exception ex) { Log.Warn($"recaudit page {page}: {ex}"); }
            }
            if ((full && AuditPressOnly == null) || specialsOnly) { try { await AuditSpecials(); } catch (Exception ex) { Log.Warn($"recaudit specials: {ex}"); } }
        }
        finally
        {
            ClawLibrary.Data.AgentClient.Traced -= OnCall;
            Log.Warned -= OnWarn;
            _auditToasts = null;
        }
        Log.Info($"recaudit done ({count} rows)");

        // ---------------- 页面 ----------------

        bool PageIs(string id) => id switch
        {
            "perf" => _perfOpen,
            "disp" => (_dsOpen || _stOpen) && _cpComp == "disp",
            "sys" => _syOpen,
            _ => _stOpen && _cpComp == null,
        };

        async Task Open(string id)
        {
            if (_perfOpen) ClosePerf(instant: true);
            if (_dsOpen) CloseDisplay(instant: true);
            if (_syOpen) CloseSystem(instant: true);
            if (_stOpen) CloseSettingsPage(instant: true);
            await Task.Delay(400);
            _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = id;
            switch (id)
            {
                case "perf": OpenPerf(); break;
                case "disp": _cpComp = "disp"; OpenDisplay(); break;
                case "sys": OpenSystem(); break;
                default: OpenSettingsPage(); if (!CpSettingsIds.Contains(_stCat)) StCategoryJump(0); break;
            }
            await Task.Delay(2500);
        }

        async Task Reload()
        {
            if (_perfOpen) await PerfRefresh(false);
            else if (_dsOpen) await DsRefresh();
            else if (_syOpen) await SyRefresh();
            else if (_stOpen) await StRefresh();
            CpRepaint();
            await Task.Delay(300);
        }

        // 弹出层 / 子页面的指纹：变了 = 按下去打开了什么，要退回来
        string Modal() => $"{_perfOpen}{_dsOpen}{_syOpen}{_stOpen}{_gpOpen}{_agOpen}{_shOpen}|{_cpDrop}|{_perfCurveEdit}|{StEditing}|{_stBrowse}|{_lgPage}|{_stCat}|{_gpPicker != null}|{GsOverlay}|{_cpComp}";

        // 进分类 cat 的右列
        async Task<bool> EnterCat(string id, string cat)
        {
            if (!PageIs(id)) await Open(id);
            for (int k = 0; k < 4 && CpZone == 1; k++) { CcChromeBack(); await Task.Delay(300); }
            var rows = SettingsRows;
            var cs = CpCats(rows);
            int at = cs.FindIndex(c => c.Name == cat);
            if (at < 0) return false;
            CpGoCat(rows, cs, at);
            await Task.Delay(700);
            CcActivate();
            await Task.Delay(500);
            return CpZone == 1;
        }

        // 行重建以后按标题找回来（同名的取离原来位置最近的）
        int FindRow(string title, int near)
        {
            var rows = SettingsRows;
            int best = -1;
            for (int i = 0; i < rows.Count; i++)
                if (!rows[i].Section && rows[i].Title == title && (best < 0 || Math.Abs(i - near) < Math.Abs(best - near))) best = i;
            return best;
        }

        bool Focus(string title, ref int near)
        {
            int i = FindRow(title, near);
            if (i < 0) return false;
            near = i;
            SettingsFocus = i;
            if (!_stOpen) _cpZone = 1;
            CpRepaint();
            return true;
        }

        async Task AuditPage(string id)
        {
            await Open(id);
            await Reload();
            var cats = CpCats(SettingsRows).Select(c => c.Name).ToList();
            Log.Info($"recaudit page {id}: {string.Join(" / ", cats)}");
            foreach (var cat in cats)
            {
                if (!await EnterCat(id, cat)) { Write(new JsonObject { ["page"] = id, ["cat"] = cat, ["verdict"] = "empty" }); continue; }
                var seen = new HashSet<string>();
                for (int guard = 0; guard < 80; guard++)
                {
                    MarkInput();
                    if (CpRow is not { } r) break;
                    int at = SettingsFocus;
                    string title = r.Title;
                    if (!seen.Add(title + "@" + at)) break;
                    await AuditRow(id, cat, r);
                    // 回到这一行：页面可能被关了、换了分类、行重建了
                    if (!PageIs(id) || CpZone != 1 || CpCats(SettingsRows).ElementAtOrDefault(CpCatIndex(SettingsRows, CpCats(SettingsRows))).Name != cat)
                        if (!await EnterCat(id, cat)) break;
                    if (!Focus(title, ref at)) break;
                    int before = SettingsFocus;
                    CcMove(Direction.Down);
                    await Task.Delay(250);
                    if (SettingsFocus == before || CpRow == null) break;
                }
            }
        }

        // ---------------- 一行 ----------------

        string Kind(PerfRow r) =>
            r.Buttons != null ? "card"
            : CpIsSwatchGrid(r) ? "swatch"
            : CpIsColorPickerEntry(r) ? "colorpicker"
            : CpIsPick(r) ? "pick"
            : CpIsSlider(r) ? "slider"
            : CpIsStepper(r) ? "stepper"
            : r.Choices is { Length: 2 } ? "toggle"
            : r.Press != null || r.Sub || r.Pill != null ? "action"
            : "info";

        string Desc(PerfRow? r, string kind) => r == null ? "(没了)" : kind switch
        {
            "toggle" or "pick" => $"{r.Choice}:{CpOpts(r)?.ElementAtOrDefault(r.Choice)}",
            "slider" => $"{r.Number}",
            _ => $"{r.Value}|{r.Pill}|{r.Note}",
        };

        (int c, int w, int t) Mark() { lock (calls) lock (warns) return (calls.Count, warns.Count, _auditToasts!.Count); }
        (List<string> c, List<string> w, List<string> t) Since((int c, int w, int t) m)
        {
            lock (calls) lock (warns)
                return (calls.Skip(m.c).Where(x => !x.StartsWith("get_") && !x.StartsWith("widget_state")).ToList(), warns.Skip(m.w).ToList(), _auditToasts!.Skip(m.t).ToList());
        }

        // 改一下：开关按一次；下拉打开 → 挪一格 → 选；滑块 / 步进挪一格
        async Task Change(string kind, string title, int near, int d)
        {
            if (!Focus(title, ref near)) return;
            switch (kind)
            {
                case "toggle": CcActivate(); break;
                case "pick":
                    CcActivate(); await Task.Delay(300);
                    if (_cpDrop < 0) return;
                    CcMove(d > 0 ? Direction.Down : Direction.Up); await Task.Delay(200);
                    CcActivate();
                    break;
                default: CcMove(d > 0 ? Direction.Right : Direction.Left); break;
            }
        }

        async Task AuditRow(string id, string cat, PerfRow r)
        {
            if (AuditPressOnly != null && !AuditPressOnly.Contains(r.Title)) { Log.Info($"recpress pass {id}/{cat}/{r.Title}{(r.Disabled ? " (disabled)" : "")}"); return; }
            count++;
            string kind = Kind(r);
            string title = r.Title;
            int near = SettingsFocus;
            var rec = new JsonObject { ["page"] = id, ["cat"] = cat, ["title"] = title, ["note"] = r.Note, ["kind"] = kind, ["before"] = Desc(r, kind) };
            if (r.Disabled) rec["disabled"] = true;
            if (!press || r.Disabled || kind is "info" or "card" or "swatch" or "colorpicker") { rec["verdict"] = press ? "not-tested" : "listed"; Write(rec); return; }
            string text = $"{r.Title} {r.Value} {r.Pill} {r.Note}";
            if (full && AuditSpecial.Contains(title)) { rec["verdict"] = "special"; Write(rec); return; }
            if (AuditPressOnly == null && (full ? cat == "更新" || AuditNever.IsMatch(title) : AuditSkipCats.Contains(cat) || (kind == "action" ? AuditRiskyAction.IsMatch(text) : AuditRiskyChange.IsMatch(r.Title)))) { rec["verdict"] = "skipped-risky"; Write(rec); return; }

            var m = Mark();
            string modal0 = Modal();
            string before0 = Desc(r, kind);
            if (kind == "action")
            {
                CcActivate();
                await Task.Delay(400);
                // 「再按一次确认」：全测时按到底
                if (full && (_stArmed != null || _syArmed != null)) { rec["confirmed"] = true; CcActivate(); }
                await Task.Delay(title == "重启工具箱后台" ? 12000 : title is "还原所选备份" or "恢复默认" ? 15000 : 2500);
                if (title == "安装或更新后台")
                {
                    // 装完才算：最多等 5 分钟
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (_backendSetupRunning && sw.Elapsed.TotalSeconds < 300) await Task.Delay(1000);
                    rec["seconds"] = Math.Round(sw.Elapsed.TotalSeconds + 2.5, 1);
                    await Task.Delay(3000);
                }
                if (title == "重新运行首次设置")
                {
                    // 一路按确定走完；准备那一步自己装组件，等它走完
                    var steps = new List<string>();
                    for (int k = 0; k < 80 && OobeOpen; k++)
                    {
                        steps.Add(_obStep.ToString());
                        if (_obStep == ObStep.Prepare) { await Task.Delay(1500); continue; }
                        ObActivate();
                        await Task.Delay(2200);
                    }
                    rec["oobe"] = string.Join(">", steps.Distinct());
                    if (OobeOpen) { rec["oobeStuck"] = _obStep.ToString(); ObFinish(); await Task.Delay(1500); }
                }
                if (title is "更换 Steam 账户" or "连接 Steam")
                {
                    await Task.Delay(2000);
                    rec["waitingBrowser"] = _connectCancel != null;
                    _connectCancel?.Cancel();
                    await Task.Delay(2000);
                }
                // 按键测试：弹出的输入框（密钥等）只看能不能打开，不提交
                if (AuditPressOnly != null && StEditing) { rec["editOpened"] = true; StEditEnd(false); await Task.Delay(500); }
                string modal1 = Modal();
                int i1 = FindRow(title, near);
                string after = i1 >= 0 ? Desc(SettingsRows[i1], kind) : "(没了)";
                // 退回来
                for (int k = 0; k < 5 && Modal() != modal0; k++) { CcChromeBack(); await Task.Delay(600); }
                var (c, w, t) = Since(m);
                rec["after"] = after; rec["opened"] = modal1 != modal0 ? modal1 : null;
                rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                bool err = c.Any(x => x.Contains('✗')) || w.Count > 0;
                bool badToast = t.Any(x => AuditBadToast.IsMatch(x));
                rec["verdict"] = err && t.Count == 0 ? "silent-fail"
                    : err || badToast ? "fail-shown"
                    : modal1 != modal0 ? "opened"
                    : after != before0 || c.Count > 0 || t.Count > 0 ? "ok"
                    : "no-reaction";
                Write(rec);
                return;
            }

            int dir = 1;
            if (kind == "pick" && r.Choice >= (CpOpts(r)?.Length ?? 0) - 1) dir = -1;
            if (kind == "slider" && r.Number >= r.Maximum) dir = -1;
            string before = Desc(r, kind);
            await Change(kind, title, near, dir);
            await Task.Delay(1800);
            int j = FindRow(title, near);
            string after1 = j >= 0 ? Desc(SettingsRows[j], kind) : "(没了)";
            var first = Since(m);
            await Reload();
            j = FindRow(title, near);
            string after2 = j >= 0 ? Desc(SettingsRows[j], kind) : "(没了)";
            // 改回去
            var m2 = Mark();
            if (after1 != before) { await Change(kind, title, near, -dir); await Task.Delay(1800); await Reload(); }
            for (int k = 0; k < 5 && Modal() != modal0; k++) { CcChromeBack(); await Task.Delay(500); }
            j = FindRow(title, near);
            string after3 = j >= 0 ? Desc(SettingsRows[j], kind) : "(没了)";
            var second = Since(m2);
            rec["after"] = after1; rec["reloaded"] = after2; rec["restored"] = after3;
            rec["calls"] = Arr(first.c); rec["warns"] = Arr(first.w); rec["toasts"] = Arr(first.t);
            rec["restoreCalls"] = Arr(second.c); rec["restoreWarns"] = Arr(second.w); rec["restoreToasts"] = Arr(second.t);
            bool err1 = first.c.Any(x => x.Contains('✗')) || first.w.Count > 0;
            bool bad1 = first.t.Any(x => AuditBadToast.IsMatch(x));
            rec["verdict"] = err1 && first.t.Count == 0 ? "silent-fail"
                : err1 || bad1 ? "fail-shown"
                : after1 == before && first.c.Count == 0 && first.t.Count == 0 ? "no-reaction"
                : after1 == before ? "ui-unchanged"
                : after2 == before ? "reverted"
                : after3 != before ? "not-restored"
                : first.c.Count == 0 ? "ok-local"
                : "ok";
            Write(rec);
        }


        // ---------------- 手柄页（CocoonGamepad，自己的一套行） ----------------

        async Task AuditGamepad()
        {
            if (_perfOpen) ClosePerf(instant: true);
            if (_dsOpen) CloseDisplay(instant: true);
            if (_syOpen) CloseSystem(instant: true);
            if (_stOpen) CloseSettingsPage(instant: true);
            await Task.Delay(400);
            _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "pad";
            OpenGamepad();
            await Task.Delay(3000);
            await GpRefresh();
            for (int cat = 0; cat < CgpCats.Length; cat++)
            {
                string catName = CgpCats[cat].Name;
                for (int i = 0; ; i++)
                {
                    MarkInput();
                    if (!_gpOpen) { _ccLight = true; CpReset(); OpenControlCenter(quiet: true); _lsFrom = "pad"; OpenGamepad(); await Task.Delay(2500); }
                    _gpPicker = null; _cgpDrop = -1;
                    _cgpCat = cat; _cgpZone = 1; _cgpFocus = i; CgpPaint();
                    if (i >= _cgpRows.Count) break;
                    _cgpFocus = i; CgpPaint();
                    await AuditPadRow(catName, i);
                }
            }
            _gpPicker = null; _cgpDrop = -1; _cgpZone = 0; CgpPaint();
        }

        string PadDesc(CgpRow? r) => r == null ? "(没了)" : r.Kind switch
        {
            CgpRowKind.Dropdown or CgpRowKind.Toggle => $"{r.Choice}:{r.Options?.ElementAtOrDefault(r.Choice)}",
            CgpRowKind.Slider or CgpRowKind.Stepper => $"{r.Number}",
            _ => $"{r.Value}|{r.KeyBadge}|{(r.Caps == null ? "" : string.Join("+", r.Caps))}",
        };

        CgpRow? PadRow(string id, string title, int near)
        {
            CgpPaint();
            int best = -1;
            for (int k = 0; k < _cgpRows.Count; k++)
                if ((_cgpRows[k].Id == id && id.Length > 0 || _cgpRows[k].Title == title) && (best < 0 || Math.Abs(k - near) < Math.Abs(best - near))) best = k;
            if (best >= 0) _cgpFocus = best;
            return best >= 0 ? _cgpRows[best] : null;
        }

        async Task PadChange(CgpRow r, int d)
        {
            switch (r.Kind)
            {
                case CgpRowKind.Toggle: CgpActivate(); break;
                case CgpRowKind.Dropdown:
                    CgpActivate(); await Task.Delay(300);
                    if (_cgpDrop < 0) return;
                    CgpMove(d > 0 ? Direction.Down : Direction.Up); await Task.Delay(200);
                    CgpActivate();
                    break;
                case CgpRowKind.Stepper: r.StepBy?.Invoke(d); CgpPaint(); break;
                default: CgpMove(d > 0 ? Direction.Right : Direction.Left); break;
            }
        }

        async Task AuditPadRow(string cat, int i)
        {
            count++;
            var r = _cgpRows[i];
            string kind = r.Kind.ToString().ToLowerInvariant();
            string id = r.Id, title = r.Title;
            var rec = new JsonObject { ["page"] = "pad", ["cat"] = cat, ["title"] = title, ["note"] = r.Sub, ["kind"] = kind, ["before"] = PadDesc(r) };
            if (r.Disabled) { rec["disabled"] = true; rec["verdict"] = "not-tested"; rec["why"] = r.Why; Write(rec); return; }
            if (!press) { rec["verdict"] = "listed"; Write(rec); return; }
            if (full ? AuditNever.IsMatch(title) : r.Danger || AuditRiskyChange.IsMatch(title) || title.Contains("模式") && r.Kind == CgpRowKind.Dropdown && cat != "桌面模式" || r.Kind == CgpRowKind.Action && AuditRiskyAction.IsMatch($"{title} {r.Value}"))
            { rec["verdict"] = "skipped-risky"; Write(rec); return; }
            var m = Mark();
            if (r.Kind is CgpRowKind.KeyMap or CgpRowKind.Action)
            {
                string before0 = PadDesc(r);
                bool picker0 = _gpPicker != null;
                CgpActivate();
                await Task.Delay(1500);
                bool opened = _gpPicker != null && !picker0;
                string after = PadDesc(PadRow(id, title, i));
                for (int k = 0; k < 4 && _gpPicker != null; k++) { CgpBack(); await Task.Delay(400); }
                var (c, w, t) = Since(m);
                rec["after"] = after; rec["opened"] = opened ? "modal" : null;
                rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                bool err = c.Any(x => x.Contains('✗')) || w.Count > 0;
                rec["verdict"] = err && t.Count == 0 ? "silent-fail" : err || t.Any(x => AuditBadToast.IsMatch(x)) ? "fail-shown"
                    : opened ? "opened" : after != before0 || c.Count > 0 || t.Count > 0 ? "ok" : "no-reaction";
                Write(rec);
                return;
            }
            int dir = 1;
            if (r.Kind == CgpRowKind.Dropdown && r.Choice >= (r.Options?.Length ?? 0) - 1) dir = -1;
            if (r.Kind is CgpRowKind.Slider or CgpRowKind.Stepper && r.Number >= r.Max) dir = -1;
            string before = PadDesc(r);
            await PadChange(r, dir);
            await Task.Delay(1800);
            string after1 = PadDesc(PadRow(id, title, i));
            var first = Since(m);
            await GpRefresh(); await Task.Delay(400);
            string after2 = PadDesc(PadRow(id, title, i));
            var m2 = Mark();
            if (after1 != before && PadRow(id, title, i) is { } r2) { await PadChange(r2, -dir); await Task.Delay(1800); await GpRefresh(); await Task.Delay(400); }
            _cgpDrop = -1;
            string after3 = PadDesc(PadRow(id, title, i));
            var second = Since(m2);
            rec["after"] = after1; rec["reloaded"] = after2; rec["restored"] = after3;
            rec["calls"] = Arr(first.c); rec["warns"] = Arr(first.w); rec["toasts"] = Arr(first.t);
            rec["restoreCalls"] = Arr(second.c); rec["restoreWarns"] = Arr(second.w); rec["restoreToasts"] = Arr(second.t);
            bool err1 = first.c.Any(x => x.Contains('✗')) || first.w.Count > 0;
            rec["verdict"] = err1 && first.t.Count == 0 ? "silent-fail"
                : err1 || first.t.Any(x => AuditBadToast.IsMatch(x)) ? "fail-shown"
                : after1 == before && first.c.Count == 0 && first.t.Count == 0 ? "no-reaction"
                : after1 == before ? "ui-unchanged"
                : after2 == before ? "reverted"
                : after3 != before ? "not-restored"
                : first.c.Count == 0 ? "ok-local" : "ok";
            Write(rec);
        }


        // ---------------- 首页游戏菜单 →「游戏配置」（RowSheet 浮窗：小黄鸭 / Magpie / 手柄档位 / 功耗档位） ----------------

        async Task AuditGameConfig()
        {
            if (_cs?.Page is not { } home || home.Items.Count == 0) { Log.Info("recaudit game: no items"); return; }
            var g = home.Items[0];
            // 按键测试测手柄预设：要一款认得出主程序的游戏（预设那几行只在能做游戏配置档时出现）
            if (AuditPressOnly?.Contains("保存为预设") == true)
                foreach (var c in home.Items.Take(30))
                {
                    _ = RsConfigPage(c);
                    for (int w = 0; w < 25 && _gsState == null; w++) await Task.Delay(200);
                    if (Str((_gsState?["pad"] as JsonObject)?["exe"]) != null) { g = c; break; }
                }
            Log.Info($"recaudit game config: {g.Title}");
            foreach (var sub in new[] { "小黄鸭", "Magpie", "手柄档位", "功耗档位" })
            {
                RsOpen(g, home, RsConfigPage(g));
                await Task.Delay(3000);
                if (_rs is not { } rs0) continue;
                var top = rs0.Stack[^1];
                top.Rows = top.Build();
                top.Sel = Math.Max(0, top.Rows.FindIndex(r => r.Title == sub));
                RsActivate();
                await Task.Delay(2500);
                if (_rs is not { } rs || rs.Stack[^1] == top) { Write(new JsonObject { ["page"] = "game", ["cat"] = sub, ["verdict"] = "empty" }); continue; }
                var page = rs.Stack[^1];
                // 全测：小黄鸭 / Magpie 关着的话先打开（子选项这时才出现），最后关回去
                bool turnedOn = false;
                page.Rows = page.Build();
                if (full && page.Rows.Count > 0 && page.Rows[0] is { Kind: RsKind.Toggle } master && master.IsOn?.Invoke() == false)
                {
                    page.Sel = 0; RsPaint(rs); RsActivate(); turnedOn = true;
                    await Task.Delay(2500); await GameReload(rs);
                    page.Rows = page.Build();
                    Log.Info($"recaudit game {sub}: turned on for sub-options ({page.Rows.Count} rows)");
                }
                // 按键测试：预设那几行只有「按键映射 = 游戏配置档」时才出现；是全局的话先切过去，测完切回
                bool padTurned = false;
                if (AuditPressOnly != null && sub == "手柄档位" && AuditPressOnly.Contains("保存为预设"))
                {
                    for (int w = 0; w < 10 && page.Rows.FindIndex(r => r.Title == "按键映射") < 0; w++) { await Task.Delay(1000); page.Rows = page.Build(); }
                    int mi = page.Rows.FindIndex(r => r.Title == "按键映射");
                    if (mi >= 0 && page.Rows[mi].Current?.Invoke() == 0)
                    {
                        page.Rows[mi].Choose?.Invoke(1); padTurned = true;
                        await Task.Delay(4000); await GameReload(rs); page.Rows = page.Build();
                        Log.Info($"recaudit game 手柄档位: per-game mapping on for preset rows ({page.Rows.Count} rows)");
                    }
                }
                for (int i = turnedOn ? 1 : 0; i < 60; i++)
                {
                    MarkInput();
                    if (_rs != rs || rs.Stack.Count == 0 || rs.Stack[^1] != page) break;
                    page.Rows = page.Build();
                    if (i >= page.Rows.Count) break;
                    page.Sel = i; RsPaint(rs);
                    await AuditRsRow(sub, rs, page, i);
                }
                if (turnedOn && _rs == rs && rs.Stack.Count > 0 && rs.Stack[^1] == page)
                {
                    page.Rows = page.Build(); page.Sel = 0; RsPaint(rs); RsActivate();
                    await Task.Delay(2500); await GameReload(rs);
                    page.Rows = page.Build();
                    Write(new JsonObject { ["page"] = "game", ["cat"] = sub, ["title"] = sub + "（测完关回去）", ["verdict"] = page.Rows.FirstOrDefault()?.IsOn?.Invoke() == false ? "ok" : "not-restored" });
                }
                if (padTurned && _rs == rs && rs.Stack.Count > 0 && rs.Stack[^1] == page)
                {
                    page.Rows = page.Build();
                    int mi = page.Rows.FindIndex(r => r.Title == "按键映射");
                    if (mi >= 0) page.Rows[mi].Choose?.Invoke(0);
                    await Task.Delay(4000); await GameReload(rs); page.Rows = page.Build();
                    mi = page.Rows.FindIndex(r => r.Title == "按键映射");
                    Write(new JsonObject { ["page"] = "game", ["cat"] = sub, ["title"] = "按键映射（测完切回全局）", ["verdict"] = mi >= 0 && page.Rows[mi].Current?.Invoke() == 0 ? "ok" : "not-restored" });
                }
                RsCloseAll(instant: true);
                await Task.Delay(600);
            }
        }

        string RsDesc(RsRow? r) => r == null ? "(没了)" : r.Kind switch
        {
            RsKind.Toggle => r.IsOn?.Invoke() == true ? "开" : "关",
            RsKind.Pick => $"{r.Current?.Invoke()}:{r.Value}",
            _ => r.Value ?? "",
        };

        RsRow? RsFind(RsPage page, string title, int near)
        {
            page.Rows = page.Build();
            int best = -1;
            for (int k = 0; k < page.Rows.Count; k++)
                if (page.Rows[k].Title == title && (best < 0 || Math.Abs(k - near) < Math.Abs(best - near))) best = k;
            if (best >= 0) page.Sel = best;
            return best >= 0 ? page.Rows[best] : null;
        }

        async Task GameReload(RsState rs) { await GsLoad(); if (_rs == rs) RsRefresh(); await Task.Delay(300); }

        async Task AuditRsRow(string sub, RsState rs, RsPage page, int i)
        {
            var r = page.Rows[i];
            if (AuditPressOnly != null && !AuditPressOnly.Contains(r.Title)) { Log.Info($"recpress pass game/{sub}/{r.Title} {r.Kind}"); return; }
            count++;
            string kind = r.Kind.ToString().ToLowerInvariant();
            string title = r.Title;
            var rec = new JsonObject { ["page"] = "game", ["cat"] = sub, ["title"] = title, ["note"] = r.Sub, ["kind"] = kind, ["before"] = RsDesc(r) };
            if (!press || r.Kind is RsKind.Info or RsKind.Field or RsKind.Nav or RsKind.Order) { rec["verdict"] = press ? "not-tested" : "listed"; Write(rec); return; }
            if (AuditPressOnly == null && (full ? AuditNever.IsMatch(title) : r.Danger || AuditRiskyChange.IsMatch(title) || r.Kind == RsKind.Action && AuditRiskyAction.IsMatch($"{title} {r.Value}")))
            { rec["verdict"] = "skipped-risky"; Write(rec); return; }
            var m = Mark();
            if (r.Kind == RsKind.Action)
            {
                string before0 = RsDesc(r);
                int depth = rs.Stack.Count;
                RsActivate();
                await Task.Delay(2000);
                // 按键测试：保存为预设会弹输入框，填个名字提交；删除要按两下确认
                if (AuditPressOnly != null && title == "保存为预设" && StEditing && _stEditBox != null) { rec["typed"] = "按钮测试预设"; _stEditBox.Text = "按钮测试预设"; StEditEnd(true); await Task.Delay(5000); depth = rs.Stack.Count; }
                if (AuditPressOnly != null && title == "删除这个预设") { RsActivate(); await Task.Delay(5000); }
                bool opened = _rs != rs || rs.Stack.Count != depth || page.Open >= 0;
                string after = _rs == rs ? RsDesc(RsFind(page, title, i)) : "(浮窗关了)";
                for (int k = 0; k < 4 && _rs == rs && (rs.Stack.Count > depth || page.Open >= 0); k++) { RsBack(); await Task.Delay(400); }
                var (c, w, t) = Since(m);
                rec["after"] = after; rec["opened"] = opened ? "sub" : null;
                rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                bool err = c.Any(x => x.Contains('✗')) || w.Count > 0;
                rec["verdict"] = err && t.Count == 0 ? "silent-fail" : err || t.Any(x => AuditBadToast.IsMatch(x)) ? "fail-shown"
                    : opened ? "opened" : after != before0 || c.Count > 0 || t.Count > 0 ? "ok" : "no-reaction";
                Write(rec);
                return;
            }
            string before = RsDesc(r);
            async Task Flip(int d)
            {
                if (RsFind(page, title, i) is not { } row) return;
                RsPaint(rs);
                if (row.Kind == RsKind.Toggle) RsActivate();  // 开着时「→」什么都不做，A 才是翻转
                else RsMove(d > 0 ? Direction.Right : Direction.Left);
            }
            await Flip(1);
            await Task.Delay(1800);
            if (_rs != rs) { rec["verdict"] = "closed"; Write(rec); return; }
            string after1 = RsDesc(RsFind(page, title, i));
            var first = Since(m);
            await GameReload(rs);
            string after2 = RsDesc(RsFind(page, title, i));
            var m2 = Mark();
            if (after1 != before) { await Flip(-1); await Task.Delay(1800); await GameReload(rs); }
            string after3 = RsDesc(RsFind(page, title, i));
            var second = Since(m2);
            rec["after"] = after1; rec["reloaded"] = after2; rec["restored"] = after3;
            rec["calls"] = Arr(first.c); rec["warns"] = Arr(first.w); rec["toasts"] = Arr(first.t);
            rec["restoreCalls"] = Arr(second.c); rec["restoreWarns"] = Arr(second.w); rec["restoreToasts"] = Arr(second.t);
            bool err1 = first.c.Any(x => x.Contains('✗')) || first.w.Count > 0;
            rec["verdict"] = err1 && first.t.Count == 0 ? "silent-fail"
                : err1 || first.t.Any(x => AuditBadToast.IsMatch(x)) ? "fail-shown"
                : after1 == before && first.c.Count == 0 && first.t.Count == 0 ? "no-reaction"
                : after1 == before ? "ui-unchanged"
                : after2 == before ? "reverted"
                : after3 != before ? "not-restored"
                : first.c.Count == 0 ? "ok-local" : "ok";
            Write(rec);
        }


        // ---------------- 全测：单独测的三项（语言、主题、预览屏保） ----------------

        async Task AuditSpecials()
        {
            async Task<(int i, PerfRow? r)> At(string title)
            {
                if (!await EnterCat("set", title == "主题" ? "外观与主题" : "通用")) return (-1, null);
                int i = FindRow(title, 0);
                return (i, i >= 0 ? SettingsRows[i] : null);
            }
            void Pick(PerfRow r, int to) { if (r.Select != null) r.Select(to); else r.Step?.Invoke(to - r.Choice); }

            // 界面语言：换了会重启游戏库（RestartLibrary），没法在同一个进程里测完再换回来；12-15 全测时实测过（换成 English 后重启），这里不再测
            if (only?.Contains("lang") == true)
            {
                var (i, r) = await At("界面语言");
                var rec = new JsonObject { ["page"] = "set", ["cat"] = "通用", ["title"] = "界面语言", ["kind"] = "pick" };
                if (r == null) { rec["verdict"] = "missing"; Write(rec); }
                else
                {
                    bool was = I18n.En; var m = Mark();
                    Pick(r, was ? 0 : 1); await Task.Delay(3000);
                    bool changed = I18n.En != was;
                    string sample = SettingsRows.ElementAtOrDefault(i)?.Title ?? "";
                    var back = SettingsRows.ElementAtOrDefault(i) ?? r;
                    Pick(back, was ? 1 : 0); await Task.Delay(3000);
                    var (c, w, t) = Since(m);
                    rec["before"] = was ? "English" : "简体中文"; rec["after"] = sample; rec["restored"] = I18n.En == was ? "yes" : "no";
                    rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                    rec["verdict"] = !changed ? "no-reaction" : I18n.En != was ? "not-restored" : "ok";
                    Write(rec);
                }
            }
            // 主题：换到另一套，看当前主题真的变了，再换回来
            {
                var (i, r) = await At("主题");
                var rec = new JsonObject { ["page"] = "set", ["cat"] = "外观与主题", ["title"] = "主题", ["kind"] = "pick" };
                if (r == null) { rec["verdict"] = "missing"; Write(rec); }
                else
                {
                    var was = CurrentTheme; var m = Mark();
                    Pick(r, (int)was == 0 ? 1 : 0); await Task.Delay(3500);
                    var now = CurrentTheme;
                    ApplyTheme(was); await Task.Delay(3500);
                    var (c, w, t) = Since(m);
                    rec["before"] = was.ToString(); rec["after"] = now.ToString(); rec["restored"] = CurrentTheme.ToString();
                    rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                    rec["verdict"] = w.Count > 0 && t.Count == 0 ? "silent-fail" : now == was ? "no-reaction" : CurrentTheme != was ? "not-restored" : "ok";
                    Write(rec);
                }
            }
            // 预览屏保：按下去，几秒后屏保真的出来了，再退出
            {
                var (i, r) = await At("预览屏保");
                var rec = new JsonObject { ["page"] = "set", ["cat"] = "通用", ["title"] = "预览屏保", ["kind"] = "action" };
                if (r?.Press == null) { rec["verdict"] = "missing"; Write(rec); }
                else
                {
                    var m = Mark();
                    r.Press(); await Task.Delay(4500);
                    bool on = ScreensaverActive;
                    if (on) ExitScreensaver(); await Task.Delay(2000);
                    var (c, w, t) = Since(m);
                    rec["after"] = on ? "屏保出来了" : "没有屏保"; rec["calls"] = Arr(c); rec["warns"] = Arr(w); rec["toasts"] = Arr(t);
                    rec["verdict"] = on ? "ok" : "no-reaction";
                    Write(rec);
                }
            }
        }

        static JsonArray Arr(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

        void Write(JsonObject rec)
        {
            File.AppendAllText(outPath, rec.ToJsonString() + "\n");
            Log.Info($"audit {rec["page"]}/{rec["cat"]}/{rec["title"]} [{rec["kind"]}] → {rec["verdict"]}");
        }
    }
}
