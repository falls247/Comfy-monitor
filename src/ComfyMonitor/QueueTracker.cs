namespace ComfyMonitor;

/// <summary>キューを流し切ったときの集計。</summary>
internal sealed record QueueCompletion(int PromptCount, TimeSpan Elapsed);

/// <summary>
/// ポーリング結果からキューの「&gt;0 → 0」遷移を検知する。UI に依存しない純粋ロジック。
/// 未接続（null）を挟んだ場合は状態をリセットし、復帰直後の 0 で誤通知しない。
/// </summary>
internal sealed class QueueTracker
{
    private int? _prev;
    private DateTime _batchStart;
    private int _processed;

    /// <param name="queueRemaining">実行中 + 待ちの件数。未接続なら null。</param>
    /// <returns>キューを流し切ったときだけ集計を返す。</returns>
    public QueueCompletion? Update(int? queueRemaining, DateTime now)
    {
        if (queueRemaining is not int q)
        {
            _prev = null;
            return null;
        }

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
