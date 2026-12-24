namespace ComfyMonitor;

/// <summary>タイマーの設定対象（H・M・S のボタン）。</summary>
internal enum TimerUnit { Hour, Minute, Second }

/// <summary>残り時間の色の区分。</summary>
internal enum TimerTone
{
    Normal,
    /// <summary>設定時間の 10% 以下。</summary>
    Low,
    /// <summary>残り 3 秒以下（超過中を含む）。</summary>
    Critical,
}

/// <summary>
/// カウントダウンタイマー（UI 非依存）。残り時間はティックで減らさず、呼び出し側が渡す経過時刻（ミリ秒）から毎回求める
/// （UI スレッドが遅れても誤差が積もらない。スリープ中の時間も含まれる時計を渡すこと）。
/// 「最後に設定した時間」（<see cref="SetTime"/>。リセット先）と、経過時間は別々に持つ。
/// </summary>
internal sealed class CountdownTimer
{
    public static readonly TimeSpan MaxSetTime = new(99, 59, 59);

    /// <summary>赤とパルスにする残り時間。</summary>
    public static readonly TimeSpan CriticalRemaining = TimeSpan.FromSeconds(3);

    private long _elapsedMs;  // 止まっている間までに進んだ分
    private long _startedMs;  // 動き出した時刻
    private bool _completed;  // 完了を知らせたか
    private bool _clearedAfterCompletion;

    public CountdownTimer(TimeSpan setTime)
    {
        SetTime = Clamp(setTime);
        LastStartedSetTime = SetTime;
    }

    public TimeSpan SetTime { get; private set; }

    /// <summary>直近でカウントを開始したときの設定時間。編集後にリセットしたときの復帰先。</summary>
    public TimeSpan LastStartedSetTime { get; private set; }

    public bool IsRunning { get; private set; }

    public TimerUnit Unit { get; set; } = TimerUnit.Minute;

    private long ElapsedMs(long nowMs) => _elapsedMs + (IsRunning ? Math.Max(0, nowMs - _startedMs) : 0);

    /// <summary>残り時間。超過していれば負。</summary>
    public TimeSpan Remaining(long nowMs) => SetTime - TimeSpan.FromMilliseconds(ElapsedMs(nowMs));

    /// <summary>止まっていて設定時間が 0 なら開始できない。</summary>
    public bool CanStart => !IsRunning && SetTime > TimeSpan.Zero;

    public void Start(long nowMs)
    {
        if (!CanStart)
        {
            return;
        }

        _startedMs = nowMs;
        LastStartedSetTime = SetTime;
        _clearedAfterCompletion = false;
        IsRunning = true;
    }

    public void Pause(long nowMs)
    {
        if (!IsRunning)
        {
            return;
        }

        _elapsedMs = ElapsedMs(nowMs);
        IsRunning = false;
    }

    /// <summary>完了後は 0 にし、それ以外は直近の開始時設定へ戻して止める。</summary>
    public void Reset()
    {
        if (_completed || _clearedAfterCompletion)
        {
            SetTime = TimeSpan.Zero;
            _clearedAfterCompletion = true;
        }
        else
        {
            SetTime = LastStartedSetTime;
        }

        IsRunning = false;
        _elapsedMs = 0;
        _completed = false;
    }

    /// <summary>設定時間を変えて止める（経過は 0 に戻る）。</summary>
    public void Set(TimeSpan time)
    {
        SetTime = Clamp(time);
        _clearedAfterCompletion = false;
        IsRunning = false;
        _elapsedMs = 0;
        _completed = false;
    }

    /// <summary>簡易タイマー。動いていても、新しい時間で数え直して開始する。</summary>
    public void Restart(TimeSpan time, long nowMs)
    {
        Set(time);
        Start(nowMs);
    }

    /// <summary>リセット先だけを変える（動いている間に settings.json を外部で編集したとき）。</summary>
    public void SetResetTarget(TimeSpan time, long nowMs)
    {
        long elapsed = ElapsedMs(nowMs);
        var remaining = Remaining(nowMs);
        SetTime = Clamp(time);
        _elapsedMs = elapsed;
        if (IsRunning)
        {
            _startedMs = nowMs;
        }

        // 変えた結果まだ残りがあるなら、完了をもう一度知らせられるようにする
        if (remaining <= TimeSpan.Zero && Remaining(nowMs) > TimeSpan.Zero)
        {
            _completed = false;
        }
    }

    /// <summary>
    /// 選んでいる単位を steps だけ増減する。止まっているときだけ。画面に出ている時間（超過中は 0）を直し、
    /// 直した値を新しい設定時間にする。60 秒・60 分は自然に繰り上がり・繰り下がる。
    /// </summary>
    public bool Adjust(int steps, long nowMs)
    {
        if (IsRunning || steps == 0)
        {
            return false;
        }

        long shown = (long)Math.Ceiling(Math.Max(0, Remaining(nowMs).TotalSeconds));
        long unit = Unit switch { TimerUnit.Hour => 3600, TimerUnit.Minute => 60, _ => 1 };
        Set(TimeSpan.FromSeconds(shown + unit * steps));
        return true;
    }

    /// <summary>完了（残り 0 秒）をまたいだら 1 回だけ true。</summary>
    public bool Poll(long nowMs)
    {
        if (_completed || !IsRunning || Remaining(nowMs) > TimeSpan.Zero)
        {
            return false;
        }

        _completed = true;
        return true;
    }

    /// <summary>残り 3 秒以下を数えている最中か（パルスを出す）。</summary>
    public bool IsCountdownWarning(long nowMs)
    {
        var r = Remaining(nowMs);
        return IsRunning && r > TimeSpan.Zero && r <= CriticalRemaining;
    }

    /// <summary>プログレスバーに出す残りの割合（0〜1）。</summary>
    public double Fraction(long nowMs) =>
        SetTime <= TimeSpan.Zero ? 0 : Math.Clamp(Remaining(nowMs) / SetTime, 0, 1);

    public static TimerTone Tone(TimeSpan remaining, TimeSpan setTime) =>
        setTime <= TimeSpan.Zero ? TimerTone.Normal
        : remaining <= CriticalRemaining ? TimerTone.Critical
        : remaining.TotalMilliseconds <= setTime.TotalMilliseconds / 10 ? TimerTone.Low
        : TimerTone.Normal;

    /// <summary>+ / - の長押し 1 回（0.5 秒ごと）で増減する数。0 は長押しで繰り返さない（時）。</summary>
    public static int RepeatStep(TimerUnit unit) => unit switch
    {
        TimerUnit.Minute => 5,
        TimerUnit.Second => 10,
        _ => 0,
    };

    private static TimeSpan Clamp(TimeSpan t) =>
        t < TimeSpan.Zero ? TimeSpan.Zero
        : t > MaxSetTime ? MaxSetTime
        : TimeSpan.FromSeconds(Math.Floor(t.TotalSeconds));
}

/// <summary>
/// ボタンを押している間の長押し（UI 非依存）。押してから 0.5 秒ごとに 1 回繰り返し、
/// 1 回でも繰り返したら、離したときの単発の増減はしない。
/// </summary>
internal sealed class HoldRepeat
{
    public const long IntervalMs = 500;

    private long _nextMs;

    public HoldRepeat(long pressedMs) => _nextMs = pressedMs + IntervalMs;

    public bool Repeated { get; private set; }

    /// <summary>繰り返す時刻が来ていれば true。遅れても溜めた分をまとめて出さない。</summary>
    public bool Poll(long nowMs)
    {
        if (nowMs < _nextMs)
        {
            return false;
        }

        _nextMs += IntervalMs;
        if (_nextMs <= nowMs)
        {
            _nextMs = nowMs + IntervalMs;
        }

        Repeated = true;
        return true;
    }
}

/// <summary>タイマー行のボタン。並びは左からこの順。</summary>
internal enum TimerButton { Start, Pause, Plus, Minus, Hour, Minute, Second, Reset }

/// <summary>タイマー行のボタンの配置（UI 非依存）。行の右端に寄せ、高さは行の高さによらず通常の 1 行分。</summary>
internal static class TimerLayout
{
    public const int Count = 8;

    public static int ButtonWidth(int buttonHeight) => Math.Max(1, (int)Math.Round(buttonHeight * 0.85));

    public static int ButtonsWidth(int buttonHeight, int spacing) => ButtonWidth(buttonHeight) * Count + spacing * (Count - 1);

    /// <summary>row の右端に寄せて、上下は中央に置く。<see cref="TimerButton"/> の順。</summary>
    public static int FitButtonHeight(int rowWidth, int preferredHeight, int spacing)
    {
        int available = Math.Max(Count, rowWidth / 2);
        int height = preferredHeight;
        while (height > 1 && ButtonsWidth(height, spacing) > available) height--;
        return height;
    }

    public static Rectangle[] ButtonRects(Rectangle row, int buttonHeight, int spacing)
    {
        int w = ButtonWidth(buttonHeight);
        int x = row.Right - ButtonsWidth(buttonHeight, spacing);
        int y = row.Top + (row.Height - buttonHeight) / 2;
        return [.. Enumerable.Range(0, Count).Select(i => new Rectangle(x + i * (w + spacing), y, w, buttonHeight))];
    }
}
