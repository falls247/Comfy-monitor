namespace ComfyMonitor;

internal sealed partial class TrayAppContext
{
    private readonly System.Windows.Forms.Timer _clockAlarmTick = new() { Interval = 250 };

    private void InitClockAlarm()
    {
        _clockAlarmTick.Tick += (_, _) => CheckClockAlarm();
        _overlay.ClockAlarmRequested += (_, _) => OpenClockAlarm();
        _overlay.AlertDismissed += (_, _) => ClearTimerSound();
        _clockAlarmTick.Start();
    }

    private void OpenClockAlarm()
    {
        using var dialog = new ClockAlarmForm(_settings.GetTheme(), DateTime.Now);
        if (dialog.ShowDialog(_overlay) != DialogResult.OK || dialog.AlarmAt is not DateTime target) return;

        _settings.ClockAlarmAt = target;
        _settings.Save();
        AppLog.Write($"alarm: 設定 {target:yyyy/MM/dd HH:mm:ss}");
    }

    private void CheckClockAlarm()
    {
        var target = _settings.ClockAlarmAt;
        var now = DateTime.Now;
        if (!ClockAlarmSchedule.IsDue(target, now) || target is not DateTime scheduled) return;

        _settings.ClockAlarmAt = null;
        _settings.Save();
        AppLog.Write($"notify clock alarm: {scheduled:yyyy/MM/dd HH:mm:ss}");
        _overlay.AlertTimerCompleted();
        _timerAlarmActive = _settings.VisualAlerts;
        BalloonNotifier.Show(_tray, 5000, "時刻アラーム", $"設定時刻 {scheduled:HH:mm:ss} になった",
            ToolTipIcon.Info, _settings.SoundTimerDone);
        UpdateTimerSound();
    }

    private void DisposeClockAlarm() => _clockAlarmTick.Dispose();
}
