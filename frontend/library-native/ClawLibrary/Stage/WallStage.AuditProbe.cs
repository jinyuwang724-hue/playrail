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

    internal async Task RecAuditAsync(bool press, string[]? only = null)
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        string outPath = Path.Combine(dir, press ? (only == null ? "audit.jsonl" : "audit-" + string.Join("-", only) + ".jsonl") : "audit-list.jsonl");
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
            foreach (var page in only ?? new[] { "perf", "disp", "sys", "set" })
            {
                try { await AuditPage(page); }
                catch (Exception ex) { Log.Warn($"recaudit page {page}: {ex}"); }
            }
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
            count++;
            string kind = Kind(r);
            string title = r.Title;
            int near = SettingsFocus;
            var rec = new JsonObject { ["page"] = id, ["cat"] = cat, ["title"] = title, ["note"] = r.Note, ["kind"] = kind, ["before"] = Desc(r, kind) };
            if (r.Disabled) rec["disabled"] = true;
            if (!press || r.Disabled || kind is "info" or "card" or "swatch" or "colorpicker") { rec["verdict"] = press ? "not-tested" : "listed"; Write(rec); return; }
            string text = $"{r.Title} {r.Value} {r.Pill} {r.Note}";
            if (AuditSkipCats.Contains(cat) || (kind == "action" ? AuditRiskyAction.IsMatch(text) : AuditRiskyChange.IsMatch(r.Title))) { rec["verdict"] = "skipped-risky"; Write(rec); return; }

            var m = Mark();
            string modal0 = Modal();
            string before0 = Desc(r, kind);
            if (kind == "action")
            {
                CcActivate();
                await Task.Delay(2500);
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

        static JsonArray Arr(IEnumerable<string> xs) => new(xs.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

        void Write(JsonObject rec)
        {
            File.AppendAllText(outPath, rec.ToJsonString() + "\n");
            Log.Info($"audit {rec["page"]}/{rec["cat"]}/{rec["title"]} [{rec["kind"]}] → {rec["verdict"]}");
        }
    }
}
