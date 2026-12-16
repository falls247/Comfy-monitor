namespace ComfyMonitor;

/// <summary>表示用の文字列整形。オーバーレイ・ツールチップ・通知で共用する。</summary>
internal static class Format
{
    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{t.TotalSeconds:0.0}s"
        : t.TotalHours < 1 ? $"{(int)t.TotalMinutes}:{t.Seconds:00}"
        : $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";

    public static string LastRun(LastRunInfo? last) =>
        last is null ? "--"
        : last.Duration is TimeSpan d ? $"{Duration(d)} ({last.Status})"
        : $"-- ({last.Status})";

    public static string Gb(ulong bytes) => (bytes / 1024.0 / 1024 / 1024).ToString("0.0");
}
