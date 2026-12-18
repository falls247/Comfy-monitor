namespace ComfyMonitor;

/// <summary>GPU が冷えたときの集計。TempAtDrain はキューが空になった時点の温度（GPU 値が取れていなければ null）。</summary>
internal sealed record CoolDownReady(uint TempC, uint? TempAtDrain, TimeSpan WaitedSinceDrain);

/// <summary>
/// キューを流し切った後、GPU 温度がしきい値を下回ったら「次のキューを入れてよい」と 1 回だけ知らせる（UI 非依存）。
/// ・待機の開始：QueueTracker が完了を検知したとき
/// ・待機の取り消し：冷える前にキューが再び &gt;0 になったとき（すでに次を投入済みなので知らせる意味がない）
/// ・未接続（queue=null）や GPU 値が取れないときは、待機を続ける
/// 完了した時点で冷えていれば、その場で Ready を返す（呼び出し側は、完了の通知とまとめて 1 回で出す）。
/// </summary>
internal sealed class CoolDownTracker
{
    private bool _waiting;
    private DateTime _drainedAt;
    private uint? _tempAtDrain;

    /// <summary>冷却を待っている最中か（オーバーレイに「冷却待ち」と出すのに使う）。</summary>
    public bool IsWaiting => _waiting;

    public CoolDownReady? Update(QueueCompletion? completed, int? queue, uint? tempC, int thresholdC, DateTime now)
    {
        if (completed is not null)
        {
            _waiting = true;
            _drainedAt = now;
            _tempAtDrain = tempC;
        }
        else if (queue > 0)
        {
            _waiting = false;
        }

        if (_waiting && tempC is uint t && t < thresholdC)
        {
            _waiting = false;
            return new CoolDownReady(t, _tempAtDrain, now - _drainedAt);
        }

        return null;
    }

    /// <summary>
    /// アプリを起動した直後に 1 回だけ呼ぶ。待機の状態はメモリにしか無いので、生成直後に再起動すると待機が消えてしまう。
    /// キューが空・最後の実行が window 以内に終わっている・まだしきい値以上、のときは待機から始める。
    /// </summary>
    /// <returns>待機を始めたら true。</returns>
    public bool ResumeAfterRestart(int? queue, DateTimeOffset? lastEndedAt, uint? tempC, int thresholdC,
        DateTimeOffset now, TimeSpan window)
    {
        if (_waiting || queue != 0 || lastEndedAt is not DateTimeOffset ended || tempC is not uint t || t < thresholdC)
        {
            return false;
        }

        TimeSpan since = now - ended;
        if (since < TimeSpan.Zero || since > window)
        {
            return false;
        }

        _waiting = true;
        _drainedAt = now.LocalDateTime - since; // 「キュー完了から何分」を実際の終了時刻から数える
        _tempAtDrain = null; // 完了した時点の温度は分からない
        return true;
    }

    /// <summary>通知を OFF にしたときなどに、待機をやめる。</summary>
    public void Cancel() => _waiting = false;
}

/// <summary>
/// 冷却完了を知らせた後、キューが空のまま delay が過ぎたら、もう一度だけ知らせる（UI 非依存）。
/// ・開始：CoolDownTracker が Ready を返したとき（その時刻から数える）
/// ・取り消し：キューが再び &gt;0 になった・新しく完了した・未接続になった（ComfyUI を閉じたなら知らせる意味がない）・delay が 0
/// 再通知は 1 回だけ。delay を途中で変えたら、冷却完了の時刻から数え直す。
/// </summary>
internal sealed class CoolDownReminder
{
    private DateTime? _readyAt;

    public bool IsPending => _readyAt is not null;

    /// <returns>再通知するときは、冷却完了からの経過時間。それ以外は null。</returns>
    public TimeSpan? Update(CoolDownReady? ready, QueueCompletion? completed, int? queue, TimeSpan delay, DateTime now)
    {
        if (ready is not null)
        {
            _readyAt = now; // 完了と同じポーリングで冷えていた場合も、ここから数える
        }
        else if (completed is not null || queue != 0)
        {
            _readyAt = null;
        }

        if (delay <= TimeSpan.Zero)
        {
            _readyAt = null;
        }

        if (_readyAt is DateTime at && now - at >= delay)
        {
            _readyAt = null;
            return now - at;
        }

        return null;
    }

    /// <summary>再通知までの残り時間（オーバーレイの「通知まで」に出す）。待っていなければ null。</summary>
    public TimeSpan? Remaining(TimeSpan delay, DateTime now)
    {
        if (_readyAt is not DateTime at || delay <= TimeSpan.Zero)
        {
            return null;
        }

        var left = delay - (now - at);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    public void Cancel() => _readyAt = null;
}
