namespace ComfyMonitor;

/// <summary>キューを流し切ったときの集計。</summary>
internal sealed record QueueCompletion(int PromptCount, TimeSpan Elapsed);

/// <summary>
/// ポーリング結果からキューの「&gt;0 → 0」遷移を検知する。UI に依存しない純粋ロジック。
/// 生成中の ComfyUI は応答が遅れ、ポーリングが一時的にタイムアウト（null）することがある。
/// これでリセットすると完了通知を取りこぼすので、短い途切れでは状態を保つ。
/// ResetAfter 以上つながらなかったときだけ「ComfyUI が再起動した」とみなしてリセットし、復帰直後の 0 で誤通知しない。
/// </summary>
internal sealed class QueueTracker
{
    public static readonly TimeSpan ResetAfter = TimeSpan.FromSeconds(15);

    private int? _prev;
    private DateTime? _disconnectedSince;
    private DateTime _batchStart;
    private int _processed;

    /// <param name="queueRemaining">実行中 + 待ちの件数。未接続なら null。</param>
    /// <returns>キューを流し切ったときだけ集計を返す。</returns>
    public QueueCompletion? Update(int? queueRemaining, DateTime now)
    {
        if (queueRemaining is not int q)
        {
            _disconnectedSince ??= now;
            if (now - _disconnectedSince >= ResetAfter)
            {
                _prev = null;
            }

            return null;
        }

        // 長く途切れた後に復帰した場合は、途中の null を見ていなくてもリセットする
        if (_disconnectedSince is DateTime since && now - since >= ResetAfter)
        {
            _prev = null;
        }

        _disconnectedSince = null;

        QueueCompletion? result = null;
        int prev = _prev ?? 0;

        if (_prev is null)
        {
            // 接続直後: 処理中ならそこからバッチ開始とみなす（通知はしない）
            if (q > 0)
            {
                StartBatch(now);
            }
        }
        else if (prev == 0 && q > 0)
        {
            StartBatch(now);
        }
        else if (prev > 0)
        {
            if (q < prev)
            {
                _processed += prev - q; // 途中で追加投入されても減少分だけ数える
            }

            if (q == 0)
            {
                result = new QueueCompletion(Math.Max(_processed, 1), now - _batchStart);
            }
        }

        _prev = q;
        return result;
    }

    private void StartBatch(DateTime now)
    {
        _batchStart = now;
        _processed = 0;
    }
}
