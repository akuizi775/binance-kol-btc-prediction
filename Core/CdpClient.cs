using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PredictionBacktester;

/// <summary>
/// 极简 CDP（Chrome DevTools Protocol）客户端。
/// 没有第三方依赖：用 .NET 自带的 ClientWebSocket 连浏览器调试端口。
/// </summary>
public sealed class CdpClient : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Dictionary<string, List<Action<JsonElement>>> _handlers = new();
    private int _nextId;
    private Task? _receive;
    private CancellationTokenSource? _cts;

    /// <summary>
    /// 连到浏览器的某个页面。targetId 为空时取第一个 page；
    /// 指定 targetId 则只连那个标签，这样多个窗口可以各占一个标签互不干扰。
    /// </summary>
    public static async Task<CdpClient> ConnectAsync(int port, string? targetId, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        string json;
        try
        {
            json = await http.GetStringAsync($"http://127.0.0.1:{port}/json/list", ct);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"连不上浏览器调试端口 {port}。请先点「启动浏览器」。", ex);
        }

        using var doc = JsonDocument.Parse(json);
        var wsUrl = "";
        foreach (var t in doc.RootElement.EnumerateArray())
        {
            if (!t.TryGetProperty("type", out var ty) || ty.GetString() != "page") continue;

            var id = t.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (!string.IsNullOrEmpty(targetId) && id != targetId) continue;

            wsUrl = t.TryGetProperty("webSocketDebuggerUrl", out var u) ? u.GetString() ?? "" : "";
            if (!string.IsNullOrEmpty(wsUrl)) break;
        }

        // 指定的标签没了（被关掉）就退回第一个页面
        if (string.IsNullOrEmpty(wsUrl) && !string.IsNullOrEmpty(targetId))
            return await ConnectAsync(port, null, ct);

        if (string.IsNullOrEmpty(wsUrl))
            throw new InvalidOperationException("浏览器里没有可用页面（请打开一个标签页）");

        var client = new CdpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await client._ws.ConnectAsync(new Uri(wsUrl), timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"WebSocket 连接超时（{wsUrl}）。端口能通但 WS 握手失败，可能被安全软件拦截。");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"WebSocket 连接失败：{ex.Message}（{wsUrl}）", ex);
        }

        client._cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        client._receive = client.ReceiveLoop(client._cts.Token);
        return client;
    }

    public static Task<CdpClient> ConnectAsync(int port, CancellationToken ct = default)
        => ConnectAsync(port, null, ct);

    /// <summary>
    /// 在浏览器里开一个新标签（HTTP PUT /json/new），返回它的 targetId。
    /// 采集和盯人各开一个，互不抢同一个页面。
    /// </summary>
    public static async Task<string?> NewTabAsync(int port, string url, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var resp = await http.PutAsync(
                $"http://127.0.0.1:{port}/json/new?{Uri.EscapeDataString(url)}", null, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        var buf = new byte[1 << 16];
        var sb = new StringBuilder();
        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult res;
                sb.Clear();
                do
                {
                    res = await _ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, ct);
                        return;
                    }
                    sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
                }
                while (!res.EndOfMessage);

                if (sb.Length == 0) continue;
                using var doc = JsonDocument.Parse(sb.ToString());
                var root = doc.RootElement;

                if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id))
                {
                    if (_pending.TryRemove(id, out var tcs))
                    {
                        if (root.TryGetProperty("error", out var err))
                            tcs.TrySetException(new InvalidOperationException(err.ToString()));
                        else if (root.TryGetProperty("result", out var result))
                            tcs.TrySetResult(result.Clone());
                        else
                            tcs.TrySetResult(default);
                    }
                }
                else if (root.TryGetProperty("method", out var methodEl))
                {
                    var method = methodEl.GetString() ?? "";
                    if (_handlers.TryGetValue(method, out var list))
                    {
                        var p = root.TryGetProperty("params", out var pp) ? pp.Clone() : default;
                        foreach (var h in list)
                        {
                            try { h(p); } catch { /* 单个处理器异常不影响其它 */ }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
    }

    public Task<JsonElement> SendAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var payload = JsonSerializer.Serialize(new
        {
            id,
            method,
            @params = parameters ?? new { },
        });
        var bytes = Encoding.UTF8.GetBytes(payload);
        _ = _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        return tcs.Task;
    }

    public void On(string method, Action<JsonElement> handler)
    {
        if (!_handlers.TryGetValue(method, out var list))
            _handlers[method] = list = new List<Action<JsonElement>>();
        list.Add(handler);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _cts?.Cancel();
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        catch { /* ignore */ }
        finally
        {
            _ws.Dispose();
            _cts?.Dispose();
        }
    }
}
