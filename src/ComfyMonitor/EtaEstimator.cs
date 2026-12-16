namespace ComfyMonitor;

/// <summary>キュー終了までの推定。CurrentProgress は実行中の 1 件の推定進み具合（0〜1）。</summary>
internal sealed record EtaInfo(TimeSpan Remaining, DateTimeOffset FinishAt, double CurrentProgress);

/// <summary>
/// 直近の成功した 1 件の実行時間を 1 件あたりの所要時間とみなし（エラーで即終了した時間は使わない）、キューの終了時刻を推定する（UI 非依存）。
/// 残り = 1 件の時間 × (キュー数 − 1) + max(0, 1 件の時間 − 実行中の 1 件の経過時間)。
/// 実行中の 1 件の開始時刻は、次の 2 つのうち遅い方とする。
///   ・直前のプロンプトの終了時刻（history のタイムスタンプ。連続で流しているときは、これが次の 1 件の開始時刻になる）
///   ・キューが 0 から増えた時刻（しばらく空いてから投入したとき、直前の終了時刻は古すぎる）
/// </summary>
internal sealed class EtaEstimator
{
    private int? _prevQueue;
    private DateTimeOffset? _activeSince;
    private TimeSpan? _perPrompt;

    public EtaInfo? Update(int? queue, LastRunInfo? last, DateTimeOffset now)
    {
        if (queue is not int q)
        {
            return null; // 一時的なタイムアウトのこともあるので状態は保つ（表示だけ「--」）
        }

        if (q == 0)
        {
            _activeSince = null;
        }
        else if (_prevQueue == 0)
        {
            _activeSince = now; // 空のキューに投入された
        }

        _prevQueue = q;

        if (last is { Status: "success", Duration: TimeSpan d } && d > TimeSpan.Zero)
        {
            _perPrompt = d;
        }

        if (q == 0 || _perPrompt is not TimeSpan per)
        {
            return null;
        }

        // 起動直後でキューが 0 から増えた瞬間を見ていない場合は、直前の終了時刻だけで推定する
        DateTimeOffset start = Max(last?.EndedAt, _activeSince) ?? now;
        TimeSpan elapsed = now - start;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        TimeSpan current = per > elapsed ? per - elapsed : TimeSpan.Zero; // 推定を超過したら残り 0 とみなす
        TimeSpan remaining = per * (q - 1) + current;
        double progress = Math.Min(1.0, elapsed / per);
        return new EtaInfo(remaining, now + remaining, progress);
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);
}
