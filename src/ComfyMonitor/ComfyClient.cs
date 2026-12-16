using System.Text.Json;

namespace ComfyMonitor;

/// <summary>ComfyUI の HTTP API を叩く薄いクライアント。失敗は例外にせず null で返す。</summary>
internal sealed class ComfyClient : IDisposable
{
    private readonly HttpClient _http;

    public ComfyClient(string baseUrl)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(2),
        };
    }

    /// <summary>GET /prompt → exec_info.queue_remaining。未接続なら null。</summary>
    public async Task<int?> GetQueueRemainingAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await _http.GetStringAsync("prompt", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("exec_info", out var ei)
                && ei.TryGetProperty("queue_remaining", out var qr)
                && qr.TryGetInt32(out int q))
            {
                return q;
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>GET /history?max_items=1 → 最新 1 件。取れなければ null。</summary>
    public async Task<LastRunInfo?> GetLastRunAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await _http.GetStringAsync("history?max_items=1", ct).ConfigureAwait(false);
            return HistoryParser.Parse(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();
}
