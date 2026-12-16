using System.Text.Json;

namespace ComfyMonitor;

/// <summary>直近 1 件のプロンプト実行結果。</summary>
internal sealed record LastRunInfo(string PromptId, TimeSpan? Duration, string Status);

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
            return new LastRunInfo(entry.Name, duration, statusStr);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
