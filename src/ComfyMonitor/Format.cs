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

    /// <summary>カウントダウン用。秒は切り上げ（残り 0.4 秒を 0:00 と出さない）。例：0:42、12:05、1:02:03</summary>
    public static string Countdown(TimeSpan t)
    {
        long sec = (long)Math.Ceiling(Math.Max(0, t.TotalSeconds));
        return sec >= 3600 ? $"{sec / 3600}:{sec / 60 % 60:00}:{sec % 60:00}" : $"{sec / 60}:{sec % 60:00}";
    }

    /// <summary>タイマー行の時間。残りは <see cref="Countdown"/> と同じ秒の切り上げで分を 2 桁にする（05:00、1:00:00）。
    /// 超過は秒の切り捨てで「-00:01」「-01:23」。</summary>
    public static string TimerTime(TimeSpan remaining)
    {
        long over = (long)Math.Floor(Math.Max(0, -remaining.TotalSeconds));
        string s = Countdown(over > 0 ? TimeSpan.FromSeconds(over) : remaining);
        if (s.Length == 4)
        {
            s = "0" + s;
        }

        return over > 0 ? "-" + s : s;
    }

    /// <summary>時刻アラームの残り時間（HH:MM:SS）。秒は切り上げ（残り 0.4 秒を 00:00:00 と出さない）。</summary>
    public static string AlarmCountdown(TimeSpan remaining)
    {
        long sec = (long)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        return $"{sec / 3600:00}:{sec / 60 % 60:00}:{sec % 60:00}";
    }

    /// <summary>冷却完了の再通知までの残り。秒は切り上げ（0 秒になる前に通知が出る）。例：2min05sec、0min01sec</summary>
    public static string RemindIn(TimeSpan t)
    {
        long sec = (long)Math.Ceiling(Math.Max(0, t.TotalSeconds));
        return $"{sec / 60}min{sec % 60:00}sec";
    }

    /// <summary>例：12:05 (21:45:12)。終了時刻はローカル時刻で、時・分・秒まで出す。</summary>
    public static string Eta(EtaInfo? eta) =>
        eta is null ? "--" : $"{Countdown(eta.Remaining)} ({eta.FinishAt.ToLocalTime():HH:mm:ss})";

    /// <summary>経過時間用。秒は切り捨て。例：0:42、12:05、1:02:03</summary>
    public static string Elapsed(TimeSpan t)
    {
        long sec = (long)Math.Floor(Math.Max(0, t.TotalSeconds));
        return sec >= 3600 ? $"{sec / 3600}:{sec / 60 % 60:00}:{sec % 60:00}" : $"{sec / 60}:{sec % 60:00}";
    }

    /// <summary>
    /// キューが空のときの ETA 欄。例：Done +2:35 (21:45:12)。終了時刻はローカル時刻。
    /// ComfyUI が別の PC で時計がずれていても、マイナスにはしない。
    /// </summary>
    public static string SinceFinished(DateTimeOffset endedAt, DateTimeOffset now) =>
        $"Done +{Elapsed(now - endedAt)} ({endedAt.ToLocalTime():HH:mm:ss})";

    public static string Gb(ulong bytes) => (bytes / 1024.0 / 1024 / 1024).ToString("0.0");

    /// <summary>毎秒のバイト数を 5 文字以内で。例：512B、9.8K、123K、12.3M、1.05G（1K = 1024 バイト）。</summary>
    public static string Rate(double bytesPerSec)
    {
        double v = double.IsFinite(bytesPerSec) ? Math.Max(0, bytesPerSec) : 0;
        if (v < 1000)
        {
            return $"{v:0}B";
        }

        foreach (char unit in "KMG")
        {
            v /= 1024;
            if (v < 1000 || unit == 'G')
            {
                return v < 10 ? $"{v:0.0}{unit}" : $"{v:0}{unit}";
            }
        }

        return "?";
    }
}
