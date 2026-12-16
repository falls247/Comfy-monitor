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

    /// <summary>通知を OFF にしたときなどに、待機をやめる。</summary>
    public void Cancel() => _waiting = false;
}
