namespace ComfyMonitor;

/// <summary>
/// タイマーの計測と通知。監視のポーリングとは別の Timer で数え、オーバーレイが非表示でも続ける。
/// </summary>
internal sealed partial class TrayAppContext
{
    private static readonly int[] QuickTimerMinutes = [1, 3, 5, 10, 30, 60];

    private readonly CountdownTimer _countdown;
    private readonly System.Windows.Forms.Timer _countdownTick = new() { Interval = 50 }; // 動いている間だけ回す
    private readonly System.Windows.Forms.Timer _timerSoundTick = new() { Interval = 2000 };
    private bool _timerAlarmActive;
    private readonly ToolStripMenuItem _showTimerItem;
    private readonly ToolStripMenuItem _timerLargeItem;

    // スリープ中の時間も進む時計（GetTickCount64）
    private static long TimerNow => Environment.TickCount64;

    private bool ShouldLoopTimerSound => NotificationSound.ShouldLoopTimer(_settings.LoopTimerSound, _settings.VisualAlerts,
            _timerAlarmActive, _settings.SoundTimerDone);

    private void UpdateTimerSound()
    {
        bool loop = ShouldLoopTimerSound;
        if (!loop && _timerSoundTick.Enabled) NotificationSound.StopTimerLoop();
        _timerSoundTick.Enabled = loop;
    }

    private void RepeatTimerSound()
    {
        if (!_overlay.TimerFlashActive)
        {
            ClearTimerSound();
            return;
        }

        NotificationSound.Play(NotificationSound.Resolve(_settings.SoundTimerDone, NotificationSound.MediaDirectory, File.Exists),
            timerLoop: true);
    }

    private void ClearTimerSound()
    {
        _timerAlarmActive = false;
        UpdateTimerSound();
    }

    private void DismissNotificationSound()
    {
        _timerAlarmActive = false;
        _timerSoundTick.Stop();
        NotificationSound.Stop();
    }

    private void TickCountdown()
    {
        long now = TimerNow;
        if (_countdown.Poll(now))
        {
            NotifyTimerDone();
        }

        PushTimerView();
    }

    /// <summary>今のタイマーの状態をオーバーレイに渡し、数える Timer を動かす・止める。</summary>
    private void PushTimerView()
    {
        long now = TimerNow;
        _countdownTick.Enabled = _countdown.IsRunning;
        if (_overlay is null)
        {
            return;
        }

        var remaining = _countdown.Remaining(now);
        _overlay.SetTimerView(new TimerView(Format.TimerTime(remaining), Math.Round(_countdown.Fraction(now), 3),
            CountdownTimer.Tone(remaining, _countdown.SetTime), _countdown.IsRunning, _countdown.CanStart, _countdown.Unit));
        _overlay.SetCountdownWarning(_countdown.IsCountdownWarning(now));
    }

    private bool ResetElapsedTimerOnClick()
    {
        if (_countdown.SetTime <= TimeSpan.Zero || _countdown.Remaining(TimerNow) > TimeSpan.Zero) return false;
        OnTimerButton(TimerButton.Reset, 0);
        return true;
    }

    private void OnTimerButton(TimerButton button, int steps)
    {
        TickCountdown(); // 操作の前に、ちょうど 0 秒をまたいでいないかを確かめる
        long now = TimerNow;
        switch (button)
        {
            case TimerButton.Start:
                _countdown.Start(now);
                break;
            case TimerButton.Pause:
                _countdown.Pause(now);
                ClearTimerSound();
                _overlay.ClearTimerAlert();
                break;
            case TimerButton.Reset:
                _countdown.Reset();
                SaveTimerSetTime();
                ClearTimerSound();
                _overlay.ClearTimerAlert();
                break;
            case TimerButton.Plus or TimerButton.Minus:
                if (_countdown.Adjust(steps, now))
                {
                    ClearTimerSound();
                    _overlay.ClearTimerAlert();
                    SaveTimerSetTime();
                }

                break;
            default:
                _countdown.Unit = button switch
                {
                    TimerButton.Hour => TimerUnit.Hour,
                    TimerButton.Minute => TimerUnit.Minute,
                    _ => TimerUnit.Second,
                };
                break;
        }

        if (button is TimerButton.Start or TimerButton.Pause or TimerButton.Reset)
        {
            AppLog.Write($"timer: {button}（残り {Format.TimerTime(_countdown.Remaining(now))}）");
        }

        PushTimerView();
    }

    private void SaveTimerSetTime()
    {
        _settings.TimerSeconds = (int)_countdown.SetTime.TotalSeconds;
        _settings.Save();
    }

    private void StartQuickTimer(int minutes)
    {
        ClearTimerSound();
        _overlay.ClearTimerAlert();
        _countdown.Restart(TimeSpan.FromMinutes(minutes), TimerNow);
        _settings.TimerSeconds = minutes * 60;
        _settings.ShowTimer = true;
        _settings.Save();
        AppLog.Write($"timer: 簡易タイマー {minutes} 分");
        PushTimerView();
        _overlay.SetTimerShown(true);
        if (!_overlay.Visible)
        {
            ToggleOverlay(); // 利用者が選んだ操作なので、隠していたら出す
        }
    }

    /// <summary>完了の通知。音とバルーンは 1 回だけ。オーバーレイを出したり前面にしたりはしない。</summary>
    private void NotifyTimerDone()
    {
        AppLog.Write($"notify timer: {Format.TimerTime(_countdown.SetTime)}");
        _overlay.AlertTimerCompleted();
        _timerAlarmActive = _settings.VisualAlerts;
        BalloonNotifier.Show(_tray, 5000, "タイマー完了", $"{Format.TimerTime(_countdown.SetTime)} が経過した",
            ToolTipIcon.Info, _settings.SoundTimerDone, timerLoop: ShouldLoopTimerSound);
        UpdateTimerSound();
    }

    /// <summary>監視の通知に合わせたパルス。通知そのものが無効なら出さない（呼び出し側の値が null になる）。</summary>
    private void PulseFor(QueueCompletion? done, CoolDownReady? cooled, bool reminded)
    {
        if (done is not null && _settings.NotifyOnQueueDone && _settings.PulseOnQueueDone
            || cooled is not null && _settings.PulseOnCoolDown
            || reminded && _settings.PulseOnCoolDownRemind)
        {
            _overlay.AlertExternal();
        }
    }

    private void ToggleTimer()
    {
        _settings.ShowTimer = !_settings.ShowTimer;
        _settings.Save();
        _overlay.SetTimerShown(_settings.ShowTimer); // 止めない・戻さない
    }

    private void ToggleTimerLarge()
    {
        _settings.TimerLarge = !_settings.TimerLarge;
        _settings.Save();
        _overlay.SetTimerLarge(_settings.TimerLarge);
    }

    private void UpdateTimerItems()
    {
        bool focus = _settings.GetMode() == DisplayMode.TimerOnly;
        _showTimerItem.Checked = _settings.ShowTimer || focus;
        _showTimerItem.Enabled = !focus; // タイマーフォーカスでは必ず出る
        _timerLargeItem.Checked = _settings.TimerLarge;
    }

    private ToolStripMenuItem BuildVisualAlertMenu()
    {
        var parent = new ToolStripMenuItem("視覚通知");
        void Add(string label, Func<bool> get, Action<bool> set)
        {
            var item = new ToolStripMenuItem(label, null, (_, _) =>
            {
                set(!get());
                _settings.Save();
                _overlay.SetVisualAlerts(_settings.VisualAlerts, _settings.VisualAlertDurationSec);
                if (!_settings.VisualAlerts) _timerAlarmActive = false;
                UpdateTimerSound();
            });
            item.Click += (_, _) => item.Checked = get();
            parent.DropDownOpening += (_, _) => item.Checked = get();
            parent.DropDownItems.Add(item);
        }

        Add("視覚通知を使う（パルス・フラッシュ）", () => _settings.VisualAlerts, v => _settings.VisualAlerts = v);
        parent.DropDownItems.Add(BuildVisualAlertDurationMenu());
        Add("タイマー完了音を停止まで繰り返す", () => _settings.LoopTimerSound, v => _settings.LoopTimerSound = v);
        parent.DropDownItems.Add(new ToolStripSeparator());
        Add("キュー完了でパルス", () => _settings.PulseOnQueueDone, v => _settings.PulseOnQueueDone = v);
        Add("GPU 冷却完了でパルス", () => _settings.PulseOnCoolDown, v => _settings.PulseOnCoolDown = v);
        Add("冷却完了の再通知でパルス", () => _settings.PulseOnCoolDownRemind, v => _settings.PulseOnCoolDownRemind = v);
        parent.DropDown.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
        };
        return parent;
    }

    private ToolStripMenuItem BuildVisualAlertDurationMenu()
    {
        var menu = new ToolStripMenuItem("継続時間");
        foreach (int seconds in VisualAlert.DurationChoicesSec)
        {
            var item = new ToolStripMenuItem(seconds == 0 ? "永続" : $"{seconds} 秒") { Tag = seconds };
            item.Click += (_, _) =>
            {
                _settings.VisualAlertDurationSec = seconds;
                _settings.Save();
                _overlay.SetVisualAlerts(_settings.VisualAlerts, seconds);
            };
            menu.DropDownItems.Add(item);
        }

        menu.DropDownOpening += (_, _) =>
        {
            foreach (var item in menu.DropDownItems.OfType<ToolStripMenuItem>())
            {
                item.Checked = (int)item.Tag! == _settings.VisualAlertDurationSec;
            }
        };
        return menu;
    }

    /// <summary>settings.json を外部で編集したときの、タイマーと視覚通知の反映。</summary>
    private void ApplyTimerSettings(AppSettings old)
    {
        if (old.TimerSeconds != _settings.TimerSeconds)
        {
            var time = TimeSpan.FromSeconds(_settings.TimerSeconds);
            if (_countdown.IsRunning)
            {
                _countdown.SetResetTarget(time, TimerNow);
            }
            else
            {
                _countdown.Set(time);
                ClearTimerSound();
                _overlay.ClearTimerAlert();
            }
        }

        _overlay.SetVisualAlerts(_settings.VisualAlerts, _settings.VisualAlertDurationSec);
        if (!_settings.VisualAlerts) _timerAlarmActive = false;
        UpdateTimerSound();
        _overlay.SetTimerShown(_settings.ShowTimer);
        _overlay.SetTimerLarge(_settings.TimerLarge);
        PushTimerView();
    }
}
