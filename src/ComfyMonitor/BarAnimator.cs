namespace ComfyMonitor;

/// <summary>
/// バーの表示値を目標値へ指数的に近づける（UI 非依存）。
/// 時定数 τ ごとに残り差の約 63% を詰めるので、τ を更新間隔の 3 割程度にすると、次の取得までに動きがほぼ収まり、途切れなく動いて見える。
/// </summary>
internal sealed class BarAnimator
{
    private const double SnapEpsilon = 0.0005; // 0.05% 未満の差は描画上同じなので吸着させて停止する

    private readonly Dictionary<string, double> _shown = new();
    private readonly Dictionary<string, double> _target = new();

    public double TimeConstantMs { get; set; } = 300;

    /// <summary>まだ動いている値があるか。</summary>
    public bool IsAnimating { get; private set; }

    /// <summary>目標値を設定する。初めてのキーはアニメーションせず即座にその値にする。</summary>
    public void SetTarget(string key, double value)
    {
        value = Math.Clamp(value, 0, 1);
        _target[key] = value;
        if (!_shown.ContainsKey(key))
        {
            _shown[key] = value;
        }
        else if (Math.Abs(_shown[key] - value) >= SnapEpsilon)
        {
            IsAnimating = true;
        }
    }

    public double Get(string key) => _shown.TryGetValue(key, out double v) ? v : 0;

    /// <summary>dtMs 経過分だけ進める。まだ動いていれば true。</summary>
    public bool Step(double dtMs)
    {
        if (!IsAnimating)
        {
            return false;
        }

        double k = TimeConstantMs <= 0 ? 1 : 1 - Math.Exp(-Math.Max(dtMs, 0) / TimeConstantMs);
        bool moving = false;
        foreach (var (key, target) in _target)
        {
            double cur = _shown[key];
            double next = cur + (target - cur) * k;
            if (Math.Abs(target - next) < SnapEpsilon)
            {
                next = target;
            }
            else
            {
                moving = true;
            }

            _shown[key] = next;
        }

        IsAnimating = moving;
        return moving;
    }

    /// <summary>更新間隔に合わせた時定数（80〜1500 ms）。</summary>
    public static double TimeConstantFor(int pollIntervalMs) => Math.Clamp(pollIntervalMs * 0.3, 80, 1500);
}
