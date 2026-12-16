using System.Text.Json;

namespace ComfyMonitor;

/// <summary>ComfyUI の /view で取得できる画像の参照。Type は "output"（保存画像）か "temp"（プレビュー用の一時画像）。</summary>
internal sealed record ImageRef(string Filename, string Subfolder, string Type);

/// <summary>直近 1 件のプロンプト実行結果。Images は保存画像を優先し、無ければ一時画像。</summary>
/// EndedAt は実行終了時刻（history のタイムスタンプ）。ETA の計算で、次の 1 件の開始時刻として使う。
internal sealed record LastRunInfo(
    string PromptId, TimeSpan? Duration, string Status, IReadOnlyList<ImageRef> Images, DateTimeOffset? EndedAt = null);

/// <summary>ComfyUI の GET /history?max_items=1 の応答を解釈する。</summary>
internal static class HistoryParser
{
    /// <summary>
    /// 応答は { "&lt;prompt_id&gt;": { "status": { "status_str": "...", "messages": [[type, {timestamp: ms}], ...] } } }。
    /// 空・形式違いなら null を返し、呼び出し側は「--」表示にする。
    /// </summary>
    public static LastRunInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            JsonProperty? last = null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                last = p; // max_items=1 でも念のため末尾（最新）を採用
            }

            if (last is not { } entry || !entry.Value.TryGetProperty("status", out var status)
                || status.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string statusStr = status.TryGetProperty("status_str", out var ss) && ss.ValueKind == JsonValueKind.String
                ? ss.GetString() ?? "unknown"
                : "unknown";

            long? start = null, end = null;
            if (status.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in msgs.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Array || m.GetArrayLength() < 2)
                    {
                        continue;
                    }

                    string? type = m[0].ValueKind == JsonValueKind.String ? m[0].GetString() : null;
                    var body = m[1];
                    if (body.ValueKind != JsonValueKind.Object
                        || !body.TryGetProperty("timestamp", out var ts)
                        || !ts.TryGetInt64(out long t))
                    {
                        continue;
                    }

                    switch (type)
                    {
                        case "execution_start":
                            start = t;
                            break;
                        case "execution_success":
                        case "execution_error":
                        case "execution_interrupted":
                            end = t;
                            break;
                    }
                }
            }

            TimeSpan? duration = start is long s && end is long e && e >= s
                ? TimeSpan.FromMilliseconds(e - s)
                : null;
            DateTimeOffset? endedAt = end is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            return new LastRunInfo(entry.Name, duration, statusStr, ParseImages(entry.Value), endedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// outputs.&lt;node_id&gt;.images[] を集める。ワークフロー途中の PreviewImage が出す temp 画像も混ざるため、
    /// output があれば output だけ、無ければ temp を返す。並び順は応答の順（ノード順）。
    /// </summary>
    private static IReadOnlyList<ImageRef> ParseImages(JsonElement entry)
    {
        if (!entry.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var all = new List<ImageRef>();
        foreach (var node in outputs.EnumerateObject())
        {
            if (node.Value.ValueKind != JsonValueKind.Object
                || !node.Value.TryGetProperty("images", out var images)
                || images.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var img in images.EnumerateArray())
            {
                if (img.ValueKind == JsonValueKind.Object
                    && img.TryGetProperty("filename", out var fn) && fn.ValueKind == JsonValueKind.String
                    && fn.GetString() is { Length: > 0 } name)
                {
                    all.Add(new ImageRef(name, GetString(img, "subfolder") ?? "", GetString(img, "type") ?? "output"));
                }
            }
        }

        var outputsOnly = all.Where(i => i.Type == "output").ToList();
        return outputsOnly.Count > 0 ? outputsOnly : all;
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
