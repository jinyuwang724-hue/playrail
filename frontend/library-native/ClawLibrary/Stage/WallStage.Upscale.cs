// 游戏配置 › 超分与补帧：OptiScaler（后台 claw_upscale）。
// 后台自己认游戏（有哪种超分接口、什么图形 API、反作弊、32 位……），这里只给开关和几个选择；
// 按下就生效：开 = 后台把 OptiScaler 装进游戏目录，关 = 逐字节还原。从游戏库启动时后台再检查一遍。
using System.Text.Json.Nodes;
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const string UpSection = "超分与补帧";
    private JsonObject? _upState;
    private string? _upFor;
    private bool _upBusy;
    private string? _upArmed;          // 有反作弊 / 联网：第一次按下先记住，3 秒内再按才开
    private long _upArmedAt;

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
                _upState = (JsonObject)o.DeepClone();
        }
        catch (Exception ex)
        {
            Log.Warn($"upscale state: {ex.Message}");
            if (_gsItem?.Id == g.Id)
                _upState = new JsonObject { ["error"] = ex.Message.Contains("不支持的后台调用") ? "后台版本太旧" : "找不到这个游戏" };
        }
        if (_gsItem?.Id != g.Id) return;
        if (_stOpen) Repaint();
        if (_rs != null) RsRefresh();
    }

    private async Task UpSet(JsonObject changes, string? done)
    {
        if (_gsItem is not { } g || _upBusy) return;
        _upBusy = true;
        try
        {
            _agent ??= new AgentClient();
            var r = await _agent.CallLong("upscale_set", 180, UpRequest(g), changes) as JsonObject;
            if (_gsItem?.Id != g.Id) return;
            if (r?["needsConfirm"] is JsonArray risk && risk.Count > 0)
            {
                _upArmed = g.Id;
                _upArmedAt = NowMs;
                Toast("再按一次开启 · " + string.Join(" / ", risk.Select(x => Str(x?["name"])).OfType<string>()));
            }
            else if (done != null) Toast(done);
        }
        catch (Exception ex) { Toast(ex.Message.Contains("不支持的后台调用") ? "后台版本太旧" : $"没有做成：{ex.Message}"); }
        finally { _upBusy = false; }
        await UpLoad(g);
    }

    private static string UpRender(JsonNode? opt) =>
        opt?["render"] is JsonArray wh && wh.Count == 2 ? $"{wh[0]}×{wh[1]}" : "游戏决定";

    private static readonly Dictionary<string, string> UpNames = new()
    {
        ["xess"] = "XeSS", ["fsr4"] = "FSR4", ["off"] = "关", ["xefg"] = "XeFG",
    };

    private void UpLocal(string key, JsonNode? value)
    {
        // 界面先动（开关立刻有反应），后台做完再按真实状态重画
        if (_upState != null) _upState[key] = value?.DeepClone();
        Repaint();
        RsRefresh();
    }

    /// <summary>画面 › 超分与补帧 的行（Cocoon 游戏配置的二级页也从这里取）。</summary>
    private void BuildGsUpscale(string wait)
    {
        _stRows.Add(new PerfRow { Section = true, Title = UpSection });
        if (_gsItem is not { } g) return;
        if (_upFor != g.Id) { _upFor = g.Id; _upState = null; _ = UpLoad(g); }
        var s = _upState;
        if (s == null) { _stRows.Add(StInfo("OptiScaler", wait.Length > 0 ? wait : "正在读取…")); return; }
        if (Str(s["error"]) is { } err) { _stRows.Add(StInfo("OptiScaler", err)); return; }
        string status = Str(s["status"]) ?? "";
        var tags = (s["tags"] as JsonArray)?.Select(Str).OfType<string>().ToArray() ?? Array.Empty<string>();
        if (status is not ("ready" or "native"))
        {
            string why = (s["reasons"] as JsonArray)?.Select(Str).OfType<string>().FirstOrDefault() ?? "用不了";
            _stRows.Add(StInfo("OptiScaler", status == "needs_mod" ? "需要 mod" : why));
            if (tags.Length > 0) _stRows.Add(StInfo("游戏的超分", string.Join(" · ", tags)));
            return;
        }
        bool on = Bool(s["enabled"]);
        var opts = s["options"] as JsonObject;
        _stRows.Add(StToggle("OptiScaler", on, v =>
        {
            var ch = new JsonObject { ["enabled"] = v };
            if (v && _upArmed == g.Id && NowMs - _upArmedAt <= 3000) { ch["riskOk"] = true; _upArmed = null; }
            UpLocal("enabled", JsonValue.Create(v));
            _ = UpSet(ch, v ? "已开启" : "已关闭 · 游戏文件已还原");
        }));
        if (tags.Length > 0) _stRows.Add(StInfo("游戏的超分", string.Join(" · ", tags)));
        if (!on) return;
        var ups = (opts?["upscaler"] as JsonArray)?.Select(Str).OfType<string>().Where(x => x != "native").ToArray() ?? new[] { "xess" };
        if (ups.Length == 0) ups = new[] { "xess" };
        string cur = Str(s["upscaler"]) ?? "xess";
        _stRows.Add(StPick("超分", ups.Select(x => UpNames.GetValueOrDefault(x, x)).ToArray(), Math.Max(0, Array.IndexOf(ups, cur)), i =>
        {
            UpLocal("upscaler", JsonValue.Create(ups[i]));
            _ = UpSet(new JsonObject { ["upscaler"] = ups[i] }, null);
        }));
        var ratios = (opts?["ratio"] as JsonArray)?.ToArray() ?? Array.Empty<JsonNode?>();
        if (ratios.Length > 0)
        {
            static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var x) ? x : null;
            double? r = Num(s["ratio"]);
            int ri = Array.FindIndex(ratios, o => Num(o?["value"]) == r);
            _stRows.Add(StPick("渲染分辨率", ratios.Select(UpRender).ToArray(), Math.Max(0, ri), i =>
            {
                var val = ratios[i]?["value"]?.DeepClone();
                UpLocal("ratio", val);
                _ = UpSet(new JsonObject { ["ratio"] = val?.DeepClone() }, null);
            }));
        }
        var fgs = (opts?["fg"] as JsonArray)?.Select(Str).OfType<string>().ToArray() ?? new[] { "off" };
        if (fgs.Length > 1)
        {
            string fg = Str(s["fg"]) ?? "off";
            _stRows.Add(StPick("补帧", fgs.Select(x => UpNames.GetValueOrDefault(x, x)).ToArray(), Math.Max(0, Array.IndexOf(fgs, fg)), i =>
            {
                UpLocal("fg", JsonValue.Create(fgs[i]));
                _ = UpSet(new JsonObject { ["fg"] = fgs[i] }, null);
            }));
        }
        string verdict = Str(s["verdict"]) ?? "";
        string active = (s["upscalerActive"] as JsonArray)?.Select(Str).OfType<string>().FirstOrDefault() ?? "";
        _stRows.Add(StInfo("上次运行", verdict switch
        {
            "verified" => active.Length > 0 ? "生效 · " + active.ToUpperInvariant() : "生效",
            "not_loaded" or "incompatible" => "没生效",
            "applied" when (Str(s["verdictWhy"]) ?? "").Length > 0 => "游戏没调用超分",
            _ => "还没运行",
        }));
    }
}
