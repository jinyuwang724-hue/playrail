// 直接和 Steam 客户端自己的界面进程说话（CEF 远程调试 127.0.0.1:8080，目标页 SharedJSContext）。
// 下载页要每秒读一次下载进度、装游戏时要接管 Steam 的安装窗口，走后台 agent 转一道太慢，这里在游戏库里自己连：
// 一条常驻的 WebSocket，Runtime.evaluate（等 Promise、按值返回）；断了下一次调用自动重连。
// 只执行本程序里拼好的固定脚本，传进去的值一律是数字或 JSON 字面量。
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace ClawLibrary.Data;

public sealed class SteamCdpException(string message) : Exception(message);

public static class SteamCdp
{
    private const int Port = 8080;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly SemaphoreSlim ConnectGate = new(1, 1), SendGate = new(1, 1);
    private static readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> Pending = new();
    private static ClientWebSocket? _ws;
    private static int _id;
    private static long _downUntil;

    /// <summary>上一次连 Steam 失败后 5 秒内不再试（Steam 没开时每秒的轮询不要每次都去碰端口）。</summary>
    public static bool RecentlyDown => Environment.TickCount64 < _downUntil;

    public static async Task<JsonNode?> Eval(string expression, int timeoutMs = 8000)
    {
        var ws = await Connect();
        int id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[id] = tcs;
        try
        {
            var msg = new JsonObject
            {
                ["id"] = id,
                ["method"] = "Runtime.evaluate",
                ["params"] = new JsonObject { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true },
            };
            var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
            await SendGate.WaitAsync();
            try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { SendGate.Release(); }
            using var cts = new CancellationTokenSource(timeoutMs);
            using (cts.Token.Register(() => tcs.TrySetException(new TimeoutException())))
            {
                var res = await tcs.Task;
                var result = res?["result"];
                if (res?["error"] is { } err) throw new SteamCdpException(err.ToJsonString());
                if (result?["exceptionDetails"] is { } ex)
                    throw new SteamCdpException((string?)ex["exception"]?["description"] ?? (string?)ex["text"] ?? "脚本出错");
                return result?["result"]?["value"]?.DeepClone();
            }
        }
        catch (WebSocketException) { Drop(); throw new SteamCdpException("Steam 界面接口断开"); }
        finally { Pending.TryRemove(id, out _); }
    }

    private static async Task<ClientWebSocket> Connect()
    {
        if (_ws is { State: WebSocketState.Open } open) return open;
        if (RecentlyDown) throw new SteamCdpException("Steam 没有运行");
        await ConnectGate.WaitAsync();
        try
        {
            if (_ws is { State: WebSocketState.Open } again) return again;
            string? url = null;
            try
            {
                var list = JsonNode.Parse(await Http.GetStringAsync($"http://127.0.0.1:{Port}/json/list")) as JsonArray;
                foreach (var t in list ?? new JsonArray())
                    if ((string?)t?["title"] == "SharedJSContext" && ((string?)t?["webSocketDebuggerUrl"])?.StartsWith($"ws://127.0.0.1:{Port}/") == true)
                    { url = (string?)t!["webSocketDebuggerUrl"]; break; }
            }
            catch (Exception) { }
            if (url == null) { _downUntil = Environment.TickCount64 + 5000; throw new SteamCdpException("Steam 没有运行"); }
            var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            using (var cts = new CancellationTokenSource(4000)) await ws.ConnectAsync(new Uri(url), cts.Token);
            _ws = ws;
            _ = Task.Run(() => ReceiveLoop(ws));
            return ws;
        }
        catch (SteamCdpException) { throw; }
        catch (Exception ex) { _downUntil = Environment.TickCount64 + 5000; throw new SteamCdpException($"连不上 Steam：{ex.GetType().Name}"); }
        finally { ConnectGate.Release(); }
    }

    private static async Task ReceiveLoop(ClientWebSocket ws)
    {
        var buf = new byte[1 << 16];
        using var ms = new MemoryStream();
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                JsonNode? msg = null;
                try { msg = JsonNode.Parse(ms.GetBuffer().AsSpan(0, (int)ms.Length)); } catch (Exception) { }
                ms.SetLength(0);
                if (msg?["id"] is { } idNode && Pending.TryGetValue((int)idNode, out var tcs)) tcs.TrySetResult(msg);
            }
        }
        catch (Exception) { }
        if (_ws == ws) Drop();
    }

    private static void Drop()
    {
        var ws = _ws;
        _ws = null;
        try { ws?.Abort(); ws?.Dispose(); } catch (Exception) { }
        foreach (var p in Pending.Values) p.TrySetException(new SteamCdpException("Steam 界面接口断开"));
    }
}
