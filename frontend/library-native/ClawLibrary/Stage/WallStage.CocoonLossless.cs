// 首页游戏菜单 › 游戏配置 › 小黄鸭（12-22 jinyu：不能只有一个开关，每款游戏一份完整的小黄鸭档）。
//   自动打开：进这款游戏自动开始（小黄鸭这份游戏配置自己的 AutoScale），开着才有延迟；
//   开关按键：手柄上按哪个键（或组合）开 / 关小黄鸭，录法和 OptiScaler 的 Insert 键同一套（WallStage.Upscale.cs），
//     存进这款游戏的手柄游戏配置档。没设过按 A 直接录；设过按 A 展开「重新录入 / 不使用」（12-22 jinyu：不单列一行清除）。
//     小黄鸭只认键盘热键、录不了手柄：按下时由后台发它自己的热键，热键变了后台自动跟着换，这里不让用户管；
//   其余：小黄鸭这份游戏配置的全部参数，按它自己的分组各一页（字段表由后台给，LSFG 4.0 / 3.1 / 2.3 都在里面）。
// 参数的读写沿用 GsLoad / GsLosslessSet（game_settings_get / set）；开关按键走 lossless_pad。
using System.Globalization;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const string DuckTitle = "小黄鸭";
    private const string DuckBehave = "行为", DuckCapture = "捕获与渲染";
    private static readonly HashSet<string> DuckOnMain = new() { "AutoScale", "AutoScaleDelay", "DrawFps" };

    /// <summary>数值项按 A 打开的选项（←/→ 仍按小黄鸭自己的步长微调）；不在表里的按步长列全。</summary>
    private static readonly Dictionary<string, double[]> DuckSteps = new()
    {
        ["ScaleFactor"] = new[] { 1, 1.2, 1.25, 1.33, 1.5, 1.7, 2, 2.5, 3, 4 },
        ["LSFG3Multiplier"] = new[] { 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 },
        ["LSFG3Target"] = new double[] { 0, 40, 48, 60, 72, 90, 100, 120, 144, 165, 240 },
        ["LSFGFlowScale"] = new double[] { 25, 30, 40, 50, 60, 70, 75, 80, 90, 100 },
        ["AutoScaleDelay"] = new double[] { 0, 1, 2, 3, 5, 8, 10, 15, 20, 30, 60 },
        ["CropInput"] = new double[] { 0, 10, 20, 30, 40, 60, 80, 100, 150, 200, 300, 400, 600 },
    };

    private JsonObject? DuckState => _gsState?["lossless"] as JsonObject;
    private JsonObject? DuckValues => DuckState?["profile"] as JsonObject;
    private IEnumerable<JsonObject> DuckGroups => (DuckState?["profileSchema"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    private static IEnumerable<JsonObject> DuckFieldsOf(JsonObject group) => (group["fields"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    private JsonObject? DuckField(string key) => DuckGroups.SelectMany(DuckFieldsOf).FirstOrDefault(f => Str(f["key"]) == key);

    private RsPage DuckPage(LibraryItem g)
    {
        RsPage? page = null;
        page = new RsPage
        {
            Title = DuckTitle,
            SkipInfo = true,
            Build = () => DuckRows(g),
            Click = RsTapRows(() => page!),
            BackHook = () => { if (_upRec == null) return false; UpRecordEnd(null, cancel: true); return true; },
            Closed = () => { if (_upRec != null) UpRecordEnd(null, cancel: true); },
        };
        return page;
    }

    private List<RsRow> DuckRows(LibraryItem g)
    {
        var rows = new List<RsRow>();
        if (_gsState == null) { rows.Add(UpInfo(DuckTitle, "…")); return rows; }
        if (!Bool(DuckState?["configured"])) { rows.Add(UpInfo(DuckTitle, "没有装")); return rows; }
        if (Str(_gsState["exe"]) == null || DuckValues == null) { rows.Add(UpInfo(DuckTitle, g.Installed ? "找不到程序" : "没有安装")); return rows; }

        if (DuckField("AutoScale") is { } auto) rows.Add(DuckRow(auto, "自动打开小黄鸭"));
        if (Bool(DuckValues["AutoScale"]) && DuckField("AutoScaleDelay") is { } delay) rows.Add(DuckRow(delay, "自动打开延迟（秒）"));

        // 后台没有这个接口（旧版本）时不出现
        if (Str(DuckState?["hotkey"]) != null)
        {
            string? key = Str(DuckState?["padKey"]);
            void Record() => UpRecordBegin(g, (src, with) => _ = DuckSaveKey(g, src, with, force: false));
            var row = new RsRow
            {
                Kind = RsKind.Pick, KeyPill = true, Title = "开关按键", Break = true,
                Value = _upRec != null ? "按下按键" : key ?? "未设置", Pulse = _upRec != null,
            };
            if (key != null && _upRec == null)
            {
                row.Options = new[] { "重新录入", "不使用" };
                row.Current = () => -1;
                row.Choose = i => { if (i == 0) Record(); else _ = DuckClearKey(g); };
            }
            else row.Press = () => { if (_upRec != null) UpRecordEnd(null, cancel: true); else Record(); };
            rows.Add(row);
        }

        bool first = true;
        if (DuckField("DrawFps") is { } fps) { var r = DuckRow(fps); r.Break = true; first = false; rows.Add(r); }
        // 帧生成放在最前面，其余按小黄鸭自己的顺序；「行为」剩下的一项并进「捕获与渲染」
        foreach (var group in DuckGroups.OrderBy(x => Str(x["title"]) == "帧生成" ? 0 : 1))
        {
            string title = Str(group["title"]) ?? "";
            if (title == DuckBehave || !DuckFieldsOf(group).Any(f => !DuckOnMain.Contains(Str(f["key"])!))) continue;
            rows.Add(new RsRow { Kind = RsKind.Nav, Title = title, Value = DuckSummary(title), Break = first, Press = () => RsPush(DuckGroupPage(title)) });
            first = false;
        }
        return rows;
    }

    private string DuckSummary(string group) => group switch
    {
        "帧生成" => DuckFieldText("FrameGeneration"),
        "缩放" => DuckFieldText("ScalingType"),
        DuckCapture => DuckFieldText("CaptureApi"),
        _ => "",
    };

    private string DuckFieldText(string key) => DuckField(key) is { } f && DuckValues is { } v ? DuckText(f, v[key] ?? f["default"]) : "";

    private RsPage DuckGroupPage(string title)
    {
        RsPage? page = null;
        page = new RsPage
        {
            Title = title,
            Click = RsTapRows(() => page!),
            Build = () =>
            {
                if (DuckValues is not { } values) return new() { UpInfo(title, "…") };
                var rows = new List<RsRow>();
                foreach (var group in DuckGroups.Where(x => Str(x["title"]) == title || title == DuckCapture && Str(x["title"]) == DuckBehave))
                    rows.AddRange(DuckFieldsOf(group).Where(f => !DuckOnMain.Contains(Str(f["key"])!) && LsFieldVisible(f, values)).Select(f => DuckRow(f)));
                return rows;
            },
        };
        return page;
    }

    // ---------------- 一个字段 → 一行 ----------------

    private static double DuckNumber(JsonNode? node) => node is JsonValue v && v.TryGetValue(out double n) ? n : Int(node);

    private static (string Text, JsonNode Value)[] DuckChoices(JsonObject field) =>
        (field["choices"] as JsonArray)?.OfType<JsonObject>().Select(c => (Str(c["label"]) ?? "", c["value"]!)).ToArray() ?? Array.Empty<(string, JsonNode)>();

    private static string DuckText(JsonObject field, JsonNode? value)
    {
        foreach (var (text, v) in DuckChoices(field))
            if (Str(field["kind"]) == "number" ? DuckNumber(v) == DuckNumber(value) : Str(v) == Str(value)) return text;
        if (Str(field["kind"]) != "number") return Str(value) ?? "";
        double n = DuckNumber(value);
        return n == 0 && Str(field["zeroLabel"]) is { } zero ? zero : n.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private RsRow DuckRow(JsonObject field, string? name = null)
    {
        string key = Str(field["key"])!, title = name ?? Str(field["title"]) ?? key, kind = Str(field["kind"]) ?? "";
        JsonNode? Now() => DuckValues?[key] ?? field["default"];
        void Set(JsonNode value) => GsLosslessSet(key, value);
        if (kind == "toggle")
            return new RsRow { Kind = RsKind.Toggle, Title = title, IsOn = () => Bool(Now()), Press = () => Set(JsonValue.Create(!Bool(Now()))), Step = _ => Set(JsonValue.Create(!Bool(Now()))) };

        var choices = DuckChoices(field).ToList();
        Action<int>? step = null;
        if (kind == "number" && choices.Count == 0)
        {
            double min = DuckNumber(field["min"]), max = DuckNumber(field["max"]), by = DuckNumber(field["step"]);
            var list = DuckSteps.GetValueOrDefault(key.StartsWith("CropInput") ? "CropInput" : key)
                ?? Enumerable.Range(0, (int)Math.Min(40, Math.Round((max - min) / by) + 1)).Select(i => Math.Round(min + i * by, 3)).ToArray();
            choices = list.Append(DuckNumber(Now())).Where(v => v >= min && v <= max).Distinct().Order()
                .Select(v => (DuckText(field, JsonValue.Create(v)), (JsonNode)JsonValue.Create(v))).ToList();
            step = d =>
            {
                double old = DuckNumber(Now()), next = Math.Clamp(Math.Round(old + d * by, 3), min, max);
                if (next != old) Set(JsonValue.Create(next));
            };
        }
        int At() => choices.FindIndex(c => kind == "number" ? DuckNumber(c.Value) == DuckNumber(Now()) : Str(c.Value) == Str(Now()));
        // 小黄鸭里选了字段表不认识的值：照原样留着，选别的才改
        if (At() < 0) choices.Insert(0, (Str(Now()) ?? DuckText(field, Now()), Now()!.DeepClone()));
        var texts = choices.Select(c => c.Text).ToArray();
        void Choose(int i) { if (i != At()) Set(choices[i].Value.DeepClone()); }
        var row = new RsRow { Kind = RsKind.Pick, Title = title, Value = DuckText(field, Now()), Step = step };
        if (texts.Length <= 5) { row.Options = texts; row.Current = At; row.Choose = Choose; }   // 原地展开放得下
        else
        {
            row.Press = () => RsPush(DuckChoicePage(title, texts, At(), Choose));
            row.Step ??= d => Choose((At() + d + texts.Length) % texts.Length);
        }
        return row;
    }

    /// <summary>选项多、原地展开会超出一屏的：单独一页，一行一个，当前的右边打勾，按 A 选中并退回。</summary>
    private RsPage DuckChoicePage(string title, string[] texts, int current, Action<int> choose)
    {
        RsPage? page = null;
        return page = new RsPage
        {
            Title = title,
            Sel = Math.Max(0, current),
            Click = RsTapRows(() => page!),
            Build = () => texts.Select((t, i) => new RsRow
            {
                Kind = RsKind.Action, Title = t, Mark = i == current,
                Press = () => { choose(i); RsPop(); },
            }).ToList(),
        };
    }

    // ---------------- 开关按键 ----------------

    private async Task DuckSaveKey(LibraryItem g, string src, string? with, bool force)
    {
        try
        {
            _agent ??= new AgentClient();
            var r = await _agent.CallLong("lossless_pad", 30, GsRequest(withKeys: true), new JsonObject { ["source"] = src, ["chordWith"] = with }, JsonValue.Create(force)) as JsonObject;
            if (_gsItem?.Id != g.Id) return;
            if (r?["conflict"] is JsonNode c)
            {
                RqAsk(g, "是否改成小黄鸭开关？", $"{Str(r["key"]) ?? src} 已是{Str(c)}", () => _ = DuckSaveKey(g, src, with, true));
                RsRefresh();
                return;
            }
            DuckTake(r);
        }
        catch (Exception ex) { Toast($"没有做成：{ex.Message}"); }
        RsRefresh();
    }

    private async Task DuckClearKey(LibraryItem g)
    {
        if (DuckState is { } now) now["padKey"] = null;   // 先显示「未设置」，没清成的话下面重新读回来
        try
        {
            _agent ??= new AgentClient();
            var r = await _agent.CallLong("lossless_pad", 30, GsRequest(withKeys: true), null) as JsonObject;
            if (_gsItem?.Id == g.Id) DuckTake(r);
        }
        catch (Exception ex) { Toast($"没有做成：{ex.Message}"); _ = GsLoad(); }
        RsRefresh();
    }

    private void DuckTake(JsonObject? r)
    {
        if (r == null || DuckState is not { } ls) return;
        foreach (var kv in r) ls[kv.Key] = kv.Value?.DeepClone();
        UpPadChanged();   // 手柄档位那页下次打开重新读
    }
}
