namespace ComfyMonitor;

/// <summary>時刻アラームの翌日判定（UI 非依存）。</summary>
internal static class ClockAlarmSchedule
{
    public static DateTime Target(DateTime now, int hour, int minute, int second)
    {
        var time = new TimeSpan(Math.Clamp(hour, 0, 23), Math.Clamp(minute, 0, 59), Math.Clamp(second, 0, 59));
        var target = now.Date + time;
        return target < now ? target.AddDays(1) : target;
    }

    /// <summary>過去の時刻を翌日に送るとき、23 時から 0 時への切り替わり以外は確認する。</summary>
    public static bool RequiresTomorrowConfirmation(DateTime now, int hour, int minute, int second)
    {
        hour = Math.Clamp(hour, 0, 23);
        var time = new TimeSpan(hour, Math.Clamp(minute, 0, 59), Math.Clamp(second, 0, 59));
        return time < now.TimeOfDay && !(now.Hour == 23 && hour == 0);
    }

    public static bool IsDue(DateTime? target, DateTime now) => target is DateTime scheduled && scheduled <= now;

    /// <summary>発報までの残り時間。未設定なら null、発報時刻を過ぎていれば 0。</summary>
    public static TimeSpan? Remaining(DateTime? target, DateTime now) =>
        target is DateTime scheduled ? (scheduled > now ? scheduled - now : TimeSpan.Zero) : null;
}
