namespace ComfyMonitor;

/// <summary>視覚通知の種類。パルスは 1 秒周期、フラッシュは 0.5 秒周期。</summary>
internal enum AlertKind { None, Pulse, Flash }

/// <summary>明滅の明るさの波形（UI 非依存）。0（通常の表示）〜1（最も明るい）。</summary>
internal static class AlertWave
{
    public const long PulsePeriodMs = 1000;
    public const long FlashPeriodMs = 500; // 2 回/秒。1 秒に 3 回を超えない

    private const double PulseRiseMs = 90;
    private const double FlashRiseMs = 40;
    private const double FlashHoldMs = 180;
    private const double FlashFallMs = 80;

    public static double Level(AlertKind kind, long elapsedMs) => kind switch
    {
        AlertKind.Pulse => Pulse(Math.Max(0, elapsedMs) % PulsePeriodMs),
        AlertKind.Flash => Flash(Math.Max(0, elapsedMs) % FlashPeriodMs),
        _ => 0,
    };

    // 鼓動ウインカー風：急に明るくなり、残りの時間をかけてゆっくり暗くなる
    private static double Pulse(double t) =>
        t < PulseRiseMs ? t / PulseRiseMs : Math.Pow(1 - (t - PulseRiseMs) / (PulsePeriodMs - PulseRiseMs), 2.2);

    // 点いたら少し保って、短く消える
    private static double Flash(double t) =>
        t < FlashRiseMs ? t / FlashRiseMs
        : t < FlashRiseMs + FlashHoldMs ? 1
        : t < FlashRiseMs + FlashHoldMs + FlashFallMs ? 1 - (t - FlashRiseMs - FlashHoldMs) / FlashFallMs
        : 0;
}

/// <summary>
/// 視覚通知の状態（UI 非依存）。原因は 3 つで、別々に持つ。
/// ・タイマー完了・時刻アラーム：フラッシュ
/// ・タイマーの残り 3 秒以下：パルス（残り時間がある間だけ）
/// ・ComfyUI の通知：パルス
/// フラッシュと ComfyUI のパルスは発報時刻を別々に持ち、継続時間を適用する。
/// 同時に起きても重ねない（フラッシュを優先し、ほかはパルス 1 つ）。<see cref="Dismiss"/>（本体のクリック）でまとめて消す。
/// </summary>
internal sealed class VisualAlert
{
    public static ReadOnlySpan<int> DurationChoicesSec => [0, 1, 3, 5, 10, 30];
    public static int NormalizeDuration(int seconds) => DurationChoicesSec.Contains(seconds) ? seconds : 0;

    private long? _flashFrom;
    private long? _pulseFrom;
    private long? _externalFrom;
    private long _durationMs;
    private bool _warning;
    private bool _warningDismissed;
    private bool _enabled = true;

    /// <summary>false にすると、今の通知も消え、新しい通知も受け付けない。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                _flashFrom = null;
                _pulseFrom = null;
                _externalFrom = null;
            }
        }
    }

    private bool PulseWanted => _externalFrom is not null || (_warning && !_warningDismissed);

    public long? NextExpiryMs
    {
        get
        {
            if (_durationMs == 0) return null;
            long? first = _flashFrom is long flash && _externalFrom is long external
                ? Math.Min(flash, external)
                : _flashFrom ?? _externalFrom;
            return first + _durationMs;
        }
    }

    public bool TimerFlashActive(long nowMs) => _flashFrom is long start && !IsExpired(start, nowMs);

    /// <returns>フラッシュが期限切れになった場合は true。</returns>
    public bool Expire(long nowMs)
    {
        if (_externalFrom is long external && IsExpired(external, nowMs)) _externalFrom = null;
        if (_flashFrom is not long flash || !IsExpired(flash, nowMs)) return false;
        _flashFrom = null;
        return true;
    }

    public bool SetDuration(int seconds, long nowMs)
    {
        // 変更前の期限を過ぎていた通知は、設定を延ばしても復活させない。
        bool flashExpired = Expire(nowMs);
        _durationMs = NormalizeDuration(seconds) * 1000L;
        return Expire(nowMs) || flashExpired;
    }

    private bool IsExpired(long startMs, long nowMs) => _durationMs > 0 && nowMs - startMs >= _durationMs;

    public AlertKind Kind =>
        !_enabled ? AlertKind.None
        : _flashFrom is not null ? AlertKind.Flash
        : PulseWanted ? AlertKind.Pulse
        : AlertKind.None;

    public double Level(long nowMs) => Kind switch
    {
        AlertKind.Flash => AlertWave.Level(AlertKind.Flash, nowMs - _flashFrom!.Value),
        AlertKind.Pulse => AlertWave.Level(AlertKind.Pulse, nowMs - (_pulseFrom ?? nowMs)),
        _ => 0,
    };

    public void TimerCompleted(long nowMs)
    {
        if (_enabled)
        {
            _flashFrom = nowMs;
        }
    }

    /// <summary>ComfyUI などの通知。すでにパルス中なら、周期はそのまま続ける。</summary>
    public void External(long nowMs)
    {
        if (!_enabled)
        {
            return;
        }

        bool was = PulseWanted;
        _externalFrom = nowMs;
        if (!was)
        {
            _pulseFrom = nowMs;
        }
    }

    /// <summary>キューの再開で ComfyUI のパルスだけを解除する。</summary>
    public bool ClearExternal()
    {
        if (_externalFrom is null) return false;
        _externalFrom = null;
        return true;
    }

    /// <summary>残り 3 秒以下を数えている最中か。解除した後は、一度外れるまで出し直さない。</summary>
    public void SetCountdownWarning(bool active, long nowMs)
    {
        bool was = PulseWanted;
        _warning = active;
        if (!active)
        {
            _warningDismissed = false;
        }
        else if (!was && PulseWanted)
        {
            _pulseFrom = nowMs;
        }
    }

    /// <summary>一時停止・リセット・新しい開始・時間の編集：タイマー由来の通知だけをやめる。</summary>
    public void ClearTimer()
    {
        _flashFrom = null;
        _warning = false;
        _warningDismissed = false;
    }

    /// <summary>今の通知をまとめて解除する。何か出していたら true。</summary>
    public bool Dismiss()
    {
        if (Kind == AlertKind.None)
        {
            return false;
        }

        _flashFrom = null;
        _externalFrom = null;
        _warningDismissed = _warning;
        return true;
    }
}
