// 游戏配置 › OptiScaler（后台 claw_upscale）。12-17 jinyu 批准的面板：
//   一张信息卡（两行式只读行，不进焦点）：
//     不能注入：能否注入 = 不可注入（橙）+ 原因；
//     能注入没注入：能否注入 = 可注入、注入 = 未注入；
//     注入了：只有 注入 = 已注入（绿）；游戏带着 OptiScaler 真跑过一次之后再加 生效 = 生效（绿）/ 未生效（橙）+ 原因。
//   注入了才有「Insert 键」：右边胶囊写录下的键（M1、View + LB）或未设置；A 开始录（胶囊「按下按键」一呼一吸），
//     下一次按的键或组合就是它，B 取消。录到的键写进这款游戏的手柄游戏配置档（和手柄档位是同一份数据）。
//   最后一张卡：一键注入 / 一键移除（转圈 + 正在注入 / 正在移除，做完提示）。
//   确认一律是「是 / 否」小窗：联网反作弊游戏注入前；录的键在这款游戏里已经有别的映射。
// 超分模型在游戏里用 OptiScaler 自己的 Insert 菜单选，这里不再有超分 / 渲染分辨率 / 补帧的选择。
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const string UpSection = "超分与补帧";
    private JsonObject? _upState;
    private string? _upFor;
    private string? _upBusy;           // 正在注入 / 正在移除（行上转圈）
    private static readonly Color UpGreen = Color.FromArgb(255, 0x30, 0xD1, 0x58), UpOrange = Color.FromArgb(255, 0xFF, 0x9F, 0x0A);

    private JsonObject UpRequest(LibraryItem g) =>
        g.Platform == "steam" && g.Id.All(char.IsDigit)
            ? new JsonObject { ["appId"] = g.Id }
            : new JsonObject { ["exe"] = g.ExePath ?? g.LocalExePath ?? Str(_gsState?["exe"]) ?? "" };

    private async Task UpLoad(LibraryItem g)
    {
        try
        {
            _agent ??= new AgentClient();
            if (await _agent.CallLong("upscale_state", 30, UpRequest(g)) is JsonObject o && _gsItem?.Id == g.Id)
                UpTake(o);
        }
        catch (Exception ex)
        {
            Log.Warn($"upscale state: {ex.Message}");
            if (_gsItem?.Id == g.Id)
                _upState = new JsonObject { ["error"] = ex.Message.Contains("不支持的后台调用") ? "后台版本太旧" : !g.Installed ? "没安装" : "找不到这个游戏" };
        }
        if (_gsItem?.Id != g.Id) return;
        if (_stOpen) Repaint();
        if (_rs != null) RsRefresh();
    }

    private void UpTake(JsonObject o)
    {
        _upState = (JsonObject)o.DeepClone();
        if (_upTags != null && Str(o["key"]) is { } k)
            _upTags[k] = (o["tags"] as JsonArray)?.Select(Str).OfType<string>().ToArray() ?? Array.Empty<string>();
    }

    /// <summary>游戏配置那一行 ▸ 前的灰字。</summary>
    private string UpNavState()
    {
        var s = _upState;
        if (s == null) return "";
        if (s["error"] != null || !Bool(s["injectable"])) return Bool(s["injected"]) ? "已注入" : "不可注入";
        if (!Bool(s["injected"])) return "可注入";
        return s["run"] is JsonObject run ? (Bool(run["ok"]) ? "生效" : "未生效") : "已注入";
    }

    private RsRow UpNavRow(LibraryItem g) => new()
    {
        Kind = RsKind.Nav, Icon = "upscale", Title = "OptiScaler", Value = UpNavState(), Press = () => RsPush(UpPage(g)),
    };

    // ---------------- 二级页 ----------------

    private RsPage UpPage(LibraryItem g)
    {
        RsPage? page = null;
        page = new RsPage
        {
            Title = "OptiScaler",
            SkipInfo = true,
            Build = () => UpRows(g),
            Click = RsTapRows(() => page!),
            BackHook = () => { if (_upRec == null) return false; UpRecordEnd(null, cancel: true); return true; },
            Closed = () => { if (_upRec != null) UpRecordEnd(null, cancel: true); },
        };
        return page;
    }

    private static RsRow UpInfo(string title, string value, Color? tint = null, bool brk = false) =>
        new() { Kind = RsKind.Info, Title = title, Value = value, Tint = tint, Break = brk };

    private List<RsRow> UpRows(LibraryItem g)
    {
        var rows = new List<RsRow>();
        var s = _upState;
        if (s == null) { rows.Add(UpInfo("能否注入", "…")); return rows; }
        if (Str(s["error"]) is { } err)
        {
            rows.Add(UpInfo("能否注入", "不可注入", UpOrange));
            rows.Add(UpInfo("原因", err));
            return rows;
        }
        bool injected = Bool(s["injected"]);
        if (!injected && !Bool(s["injectable"]))
        {
            rows.Add(UpInfo("能否注入", "不可注入", UpOrange));
            rows.Add(UpInfo("原因", Str(s["reason"]) ?? "不支持"));
            return rows;
        }
        if (!injected)
        {
            rows.Add(UpInfo("能否注入", "可注入"));
            rows.Add(UpInfo("注入", "未注入"));
        }
        else
        {
            rows.Add(UpInfo("注入", "已注入", UpGreen));
            if (s["run"] is JsonObject run)
            {
                bool ok = Bool(run["ok"]);
                rows.Add(UpInfo("生效", ok ? "生效" : "未生效", ok ? UpGreen : UpOrange));
                if (!ok && Str(run["why"]) is { } why) rows.Add(UpInfo("原因", why));
            }
            rows.Add(new RsRow
            {
                Kind = RsKind.Pick, KeyPill = true, Icon = "keyboard", Title = "Insert 键", Break = true,
                Value = _upRec != null ? "按下按键" : Str(s["insert"]) ?? "未设置", Pulse = _upRec != null,
                Press = () => { if (_upRec != null) UpRecordEnd(null, cancel: true); else UpRecordBegin(g, (src, with) => _ = UpSaveKey(g, src, with, force: false)); },
            });
        }
        string busy = _upBusy ?? "";
        rows.Add(new RsRow
        {
            Kind = RsKind.Action, Break = true, Busy = busy.Length > 0,
            Title = busy.Length > 0 ? busy : injected ? "一键移除" : "一键注入",
            Press = () => { if (_upBusy != null || _upRec != null) { Cue(Sfx.Bump); return; } if (injected) UpRemove(g); else UpInject(g, false); },
        });
        return rows;
    }

    // ---------------- 注入 / 移除 ----------------

    private void UpInject(LibraryItem g, bool riskOk)
    {
        var s = _upState;
        var risk = (s?["risk"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        if (!riskOk && risk.Count > 0 && !Bool(s?["riskOk"]))
        {
            // 联网 / 反作弊：先问（不再「3 秒内再按一次」）
            bool online = risk.Any(r => Str(r["mode"]) == "online" || Str(r["type"]) == "online");
            RqAsk(g, "是否注入？", online ? "这款游戏有联网反作弊" : "这款游戏有反作弊，注入后只能离线玩", () => UpInject(g, true), red: true);
            return;
        }
        var ch = new JsonObject { ["enabled"] = true };
        if (Str(s?["upscaler"]) is not ("xess" or "fsr4")) ch["upscaler"] = "xess";   // 原生 XeSS 的游戏：强制装 OptiScaler
        if (riskOk) ch["riskOk"] = true;
        _ = UpRun(g, "正在注入", ch, "已注入");
    }

    private void UpRemove(LibraryItem g) => _ = UpRun(g, "正在移除", new JsonObject { ["enabled"] = false }, "已移除 · 游戏文件已还原");

    private async Task UpRun(LibraryItem g, string busy, JsonObject changes, string done)
    {
        if (_upBusy != null) return;
        _upBusy = busy;
        RsRefresh();
        UpTick();
        try
        {
            _agent ??= new AgentClient();
            var r = await _agent.CallLong("upscale_set", 240, UpRequest(g), changes) as JsonObject;
            if (_gsItem?.Id == g.Id && r != null) UpTake(r);
            if (r?["needsConfirm"] is JsonArray { Count: > 0 }) { _upBusy = null; UpInject(g, false); return; }
            UpPadChanged();   // 移除会拿掉 Insert，注入时建的游戏配置档回到全局
            Toast(done);
        }
        catch (Exception ex) { Toast(ex.Message.Contains("不支持的后台调用") ? "后台版本太旧" : $"没有做成：{ex.Message}"); }
        finally { _upBusy = null; }
        if (_gsItem?.Id == g.Id) await UpLoad(g);
    }

    // ---------------- 录 Insert 键 ----------------
    // 手柄键从 XInput 读（游戏库自己的轮询，录键时它不再当导航用）；M1 / M2 没有 XInput 键：后台把固件里的 M1 / M2 临时换成
    // F22 / F23（输入层自己就是这么认背键的），这里装一个低级键盘钩子认这两个键，录完后台换回原来的映射。
    // 先按下的键松开前又按了第二个 = 组合（第一个是按住的那个）；只按一个松开 = 单键；只按 B = 取消。

    private sealed class UpRecState
    {
        public required Action<string, string?> Done;   // 录到了：键、按住的那个（OptiScaler 的 Insert 键 / 小黄鸭的开关按键共用）
        public ushort Ignore;                 // 开始录时还按着的键（按 A 进来的那一下）：松开前不算
        public string? First;
        public readonly HashSet<string> Down = new();
        public Microsoft.UI.Dispatching.DispatcherQueueTimer? Timer;
        public long Started;
    }

    private UpRecState? _upRec;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _upTicker;
    private static volatile bool _upM1, _upM2;
    private static IntPtr _upHook;
    private static LowLevelKeyboardProc? _upHookProc;

    /// <summary>录键时手柄不当导航（GamepadPoller 不投递按键）。</summary>
    public bool PadCapture => _upRec != null;

    private static readonly (ushort Mask, string Src)[] UpPadBits =
    {
        (0x1000, "A"), (0x2000, "B"), (0x4000, "X"), (0x8000, "Y"), (0x0100, "LB"), (0x0200, "RB"), (0x0020, "Back"), (0x0010, "Start"),
        (0x0040, "LS"), (0x0080, "RS"), (0x0001, "Up"), (0x0002, "Down"), (0x0004, "Left"), (0x0008, "Right"),
    };

    private void UpRecordBegin(LibraryItem g, Action<string, string?> done)
    {
        if (_upRec != null || _upBusy != null) return;
        var snap = _pad?.Last ?? default;
        _upRec = new UpRecState { Done = done, Ignore = snap.Buttons, Started = Environment.TickCount64 };
        _upM1 = _upM2 = false;
        UpHookOn();
        _ = UpBackKeys(true);
        var t = _dq.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(8);
        t.Tick += (_, _) => UpRecordPoll();
        t.Start();
        _upRec.Timer = t;
        RsRefresh();
        UpTick();
    }

    private HashSet<string> UpPressedNow(UpRecState rec)
    {
        var snap = _pad?.Last ?? default;
        rec.Ignore &= snap.Buttons;   // 进来时按着的键：松开一次之后才算
        var down = new HashSet<string>();
        foreach (var (m, src) in UpPadBits) if ((snap.Buttons & m) != 0 && (rec.Ignore & m) == 0) down.Add(src);
        if (snap.LT > 160) down.Add("LT");
        if (snap.RT > 160) down.Add("RT");
        if (_upM1) down.Add("M1");
        if (_upM2) down.Add("M2");
        return down;
    }

    private void UpRecordPoll()
    {
        if (_upRec is not { } rec) return;
        if (_rs == null || Environment.TickCount64 - rec.Started > 20000) { UpRecordEnd(null, cancel: true); return; }
        var down = UpPressedNow(rec);
        if (rec.First == null)
        {
            if (down.Count == 0) return;
            rec.First = down.Contains("M1") ? "M1" : down.Contains("M2") ? "M2" : down.First();
            rec.Down.UnionWith(down);
            if (down.Count >= 2) { var second = down.First(d => d != rec.First); UpRecordEnd((second, rec.First), cancel: false); }
            return;
        }
        // 第一个键还按着时又按了别的 → 组合（按住的那个是 chordWith）
        var extra = down.FirstOrDefault(d => d != rec.First && !rec.Down.Contains(d));
        if (down.Contains(rec.First) && extra != null) { UpRecordEnd((extra, rec.First), cancel: false); return; }
        rec.Down.IntersectWith(down.Append(rec.First));
        if (!down.Contains(rec.First))
        {
            if (rec.First == "B") UpRecordEnd(null, cancel: true);   // 只按了 B：取消
            else UpRecordEnd((rec.First, null), cancel: false);
        }
    }

    private void UpRecordEnd((string Src, string? With)? key, bool cancel)
    {
        if (_upRec is not { } rec) return;
        _upRec = null;
        rec.Timer?.Stop();
        UpHookOff();
        _ = UpBackKeys(false);
        // 松开之前别让这次按下的键再被当成导航（A / B 的按下沿已经过去，GamepadPoller 只看按下沿）
        if (cancel || key == null) { Cue(Sfx.Back); RsRefresh(); return; }
        Cue(Sfx.Positive);
        rec.Done(key.Value.Src, key.Value.With);
    }

    private async Task UpSaveKey(LibraryItem g, string src, string? with, bool force)
    {
        try
        {
            _agent ??= new AgentClient();
            var binding = new JsonObject { ["source"] = src, ["chordWith"] = with };
            var r = await _agent.CallLong("upscale_insert", 30, UpRequest(g), binding, JsonValue.Create(force)) as JsonObject;
            if (r?["conflict"] is JsonNode c)
            {
                string label = Str(r["key"]) ?? src;
                RqAsk(g, "是否改成 Insert？", $"{label} 已是{Str(c)}", () => _ = UpSaveKey(g, src, with, true));
                RsRefresh();
                return;
            }
            if (r != null && _gsItem?.Id == g.Id) UpTake(r);
            UpPadChanged();
        }
        catch (Exception ex) { Toast(ex.Message.Contains("不支持的后台调用") ? "后台版本太旧" : $"没有做成：{ex.Message}"); }
        RsRefresh();
    }

    /// <summary>后台改了这款游戏的手柄配置档：手柄档位那页下次打开重新读。</summary>
    private void UpPadChanged()
    {
        _gsPadFor = null;
        _ = GsLoad();
    }

    private async Task UpBackKeys(bool on)
    {
        try { _agent ??= new AgentClient(); await _agent.Call("upscale_record", JsonValue.Create(on)); }
        catch (Exception ex) { Log.Warn($"upscale record {on}: {ex.Message}"); }
    }

    /// <summary>录键 / 忙的时候让那一行动起来（胶囊呼吸、转圈）：30 fps 重画当前页，停了就停。</summary>
    private void UpTick()
    {
        if (_upTicker != null) return;
        var t = _dq.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(33);
        t.Tick += (_, _) =>
        {
            if ((_upRec == null && _upBusy == null) || _rs is not { } rs || rs.Stack.Count == 0 || rs.Stack[^1].Title is not ("OptiScaler" or DuckTitle))
            {
                t.Stop(); _upTicker = null;
                return;
            }
            RsPaintRows(rs, rs.Stack[^1]);
        };
        _upTicker = t;
        t.Start();
    }

    // 低级键盘钩子：只认 F22 / F23（M1 / M2），照常往下传
    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, LowLevelKeyboardProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);

    private static void UpHookOn()
    {
        if (_upHook != IntPtr.Zero) return;
        _upHookProc ??= (code, wParam, lParam) =>
        {
            if (code >= 0)
            {
                uint vk = (uint)Marshal.ReadInt32(lParam);
                int msg = (int)wParam;
                bool down = msg is 0x0100 or 0x0104, up = msg is 0x0101 or 0x0105;
                if (vk == 0x85) { if (down) _upM1 = true; else if (up) _upM1 = false; }
                else if (vk == 0x86) { if (down) _upM2 = true; else if (up) _upM2 = false; }
            }
            return CallNextHookEx(_upHook, code, wParam, lParam);
        };
        _upHook = SetWindowsHookExW(13, _upHookProc, GetModuleHandleW(null), 0);
        if (_upHook == IntPtr.Zero) Log.Warn($"upscale: keyboard hook failed {Marshal.GetLastWin32Error()}");
    }

    private static void UpHookOff()
    {
        if (_upHook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_upHook);
        _upHook = IntPtr.Zero;
        _upM1 = _upM2 = false;
    }

    /// <summary>旧的游戏设置页（画面分类）里只留一行状态；Cocoon 的游戏配置用上面的二级页。</summary>
    private void BuildGsUpscale(string wait)
    {
        _stRows.Add(new PerfRow { Section = true, Title = UpSection });
        if (_gsItem is not { } g) return;
        if (_upFor != g.Id) { _upFor = g.Id; _upState = null; _ = UpLoad(g); }
        _stRows.Add(StInfo("OptiScaler", _upState == null ? (wait.Length > 0 ? wait : "…") : UpNavState()));
    }

    // ---------------- 游戏的超分标签（菜单里封面下、标题下面一排小胶囊；不压在封面上） ----------------

    private Dictionary<string, string[]>? _upTags;
    private bool _upTagsLoading;

    private string[] UpTagsFor(LibraryItem g)
    {
        if (_upTags == null && !_upTagsLoading) _ = UpTagsLoad();
        if (_upTags == null) return Array.Empty<string>();
        string key = g.Platform == "steam" && g.Id.All(char.IsDigit) ? "steam-" + g.Id : g.Id;
        return _upTags.GetValueOrDefault(key) ?? Array.Empty<string>();
    }

    private async Task UpTagsLoad()
    {
        _upTagsLoading = true;
        try
        {
            _agent ??= new AgentClient();
            if (await _agent.CallLong("upscale_tags", 30) is JsonObject o)
                _upTags = o.ToDictionary(kv => kv.Key, kv => (kv.Value as JsonArray)?.Select(Str).OfType<string>().ToArray() ?? Array.Empty<string>());
        }
        catch (Exception ex) { Log.Warn($"upscale tags: {ex.Message}"); _upTags = new(); }
        finally { _upTagsLoading = false; }
        if (_rm is { } rm && UpTagsFor(rm.Item).Length > 0) RmPaintTitle(rm, rm.Title.Offset.Y);
    }

    private static readonly string[] UpTagOrder = { "XeSS", "XeFG", "DLSS", "DLSS FG", "FSR4", "FSR3", "FSR2", "FSR FG" };

    /// <summary>标签圆角：不用胶囊（半高），用全局统一的小圆角——和封面同一比例（RwRound × 高 × 1.5 ≈ 8）。</summary>
    private const float UpTagR = 8;

    /// <summary>一排扁平小标签，居中在 cx；白字 + 半透明白底，统一小圆角。</summary>
    private static void UpDrawTags(CanvasDrawingSession ds, string[] tags, float cx, float y)
    {
        if (tags.Length == 0) return;
        var list = tags.OrderBy(t => Array.IndexOf(UpTagOrder, t) is var i && i >= 0 ? i : 99).Take(6).ToArray();
        using var f = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 19, FontWeight = new Windows.UI.Text.FontWeight(600), WordWrapping = CanvasWordWrapping.NoWrap };
        const float h = 30, padX = 13, gap = 8;
        var widths = list.Select(t => { using var l = new CanvasTextLayout(ds, t, f, 400, h); return (float)l.LayoutBounds.Width + padX * 2; }).ToArray();
        float x = cx - (widths.Sum() + gap * (list.Length - 1)) / 2;
        for (int i = 0; i < list.Length; i++)
        {
            ds.FillRoundedRectangle(x, y, widths[i], h, UpTagR, UpTagR, Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            using var l = new CanvasTextLayout(ds, list[i], f, widths[i], h) { HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
            ds.DrawTextLayout(l, x, y, Color.FromArgb(0xE6, 0xFA, 0xFA, 0xFA));
            x += widths[i] + gap;
        }
    }
}
