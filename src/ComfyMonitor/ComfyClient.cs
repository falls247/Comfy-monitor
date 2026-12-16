using System.Runtime.InteropServices;
using System.Text.Json;

namespace ComfyMonitor;

/// <summary>ComfyUI の HTTP API を叩く薄いクライアント。失敗は例外にせず null で返す。</summary>
internal sealed class ComfyClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly HttpClient _imageHttp;

    public ComfyClient(string baseUrl)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            // 生成中（特に最後の画像保存）は応答が数秒遅れることがある。短すぎると未接続と誤判定する
            Timeout = TimeSpan.FromSeconds(5),
        };
        _imageHttp = new HttpClient
        {
            BaseAddress = _http.BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan, // 呼び出し側の CancellationToken で制御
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

    /// <summary>
    /// GET /view で画像を取り、長辺 maxSide 以下に縮小した Bitmap を返す（原寸のまま保持するとメモリを食うため）。
    /// デコードと縮小はスレッドプールで行う。失敗したら null。
    /// </summary>
    public async Task<Bitmap?> GetThumbnailAsync(ImageRef image, int maxSide, CancellationToken ct = default)
    {
        string url = ViewUrl(image);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10)); // 大きな画像用に HttpClient の 2 秒とは別に待つ
            byte[] bytes = await _imageHttp.GetByteArrayAsync(url, cts.Token).ConfigureAwait(false);
            return await Task.Run(() => Thumbnail.Create(bytes, maxSide), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException
                                       or ExternalException or OutOfMemoryException)
        {
            return null; // GDI+ は壊れた画像で ArgumentException / OutOfMemoryException を投げる
        }
    }

    /// <summary>
    /// HEAD /view で画像がまだあるかを確かめる。true＝ある、false＝消えた（404）、null＝分からない（未接続など）。
    /// 未接続のときに「消えた」と判断すると、ComfyUI を再起動するだけでプレビューが空になるので、null と区別している。
    /// </summary>
    public async Task<bool?> ImageExistsAsync(ImageRef image, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, ViewUrl(image));
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode)
            {
                return true;
            }

            return res.StatusCode == System.Net.HttpStatusCode.NotFound ? false : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static string ViewUrl(ImageRef image) =>
        $"view?filename={Uri.EscapeDataString(image.Filename)}"
        + $"&subfolder={Uri.EscapeDataString(image.Subfolder)}&type={Uri.EscapeDataString(image.Type)}";

    public void Dispose()
    {
        _http.Dispose();
        _imageHttp.Dispose();
    }
}
