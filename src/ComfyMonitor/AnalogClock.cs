using System.Drawing;
using System.Globalization;

namespace ComfyMonitor;

/// <summary>オーバーレイの時刻表示形式。</summary>
internal enum ClockStyle { Normal, Large, Analog }

/// <summary>四角いアナログ時計モードの配置・角度・日付書式の純粋ロジック（UI 非依存）。</summary>
internal static class AnalogClock
{
    /// <summary>アナログ時計モードの行高さ倍率（通常行の 6 行分）。</summary>
    public const int RowSpan = 6;

    /// <summary>
    /// サイバーパンク枠（DrawCyberCorner）の黄色の斜線と同じ傾き（Δx / Δy）。
    /// 外枠の座標: 左辺 (x, 0.16p) → (x - 0.60p, 0.84p)、右辺 (x + 0.52p, 0.16p) → (x - 0.08p, 0.84p)。
    /// </summary>
    public const float CyberHazardSlope = -0.60f / 0.68f;

    /// <summary>12 時を 0° とし、時計回りを正とした時・分・秒の角度（度）。</summary>
    public static (double HourDeg, double MinuteDeg, double SecondDeg) HandAngles(DateTime t)
    {
        double hour = ((t.Hour % 12) + t.Minute / 60.0 + t.Second / 3600.0) * 30.0;
        double minute = (t.Minute + t.Second / 60.0) * 6.0;
        double second = t.Second * 6.0;
        return (hour, minute, second);
    }

    /// <summary>角度（12 時が 0°、時計回り）の方向へ伸ばした光線と、一辺 2*half の正方形との交点（中心からの相対座標）。</summary>
    public static PointF SquareRimPoint(double angleDeg, float half)
    {
        double rad = (angleDeg - 90.0) * Math.PI / 180.0;
        double dx = Math.Cos(rad);
        double dy = Math.Sin(rad);
        double t = half / Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new PointF((float)(dx * t), (float)(dy * t));
    }

    /// <summary>角度（12 時が 0°、時計回り）と長さから、中心を原点とした針の先端座標を返す。</summary>
    public static PointF HandPoint(double angleDeg, float length)
    {
        double rad = (angleDeg - 90.0) * Math.PI / 180.0;
        return new PointF((float)(Math.Cos(rad) * length), (float)(Math.Sin(rad) * length));
    }

    /// <summary>右側 2 段表示用の年月日（上段: 年、下段: 月と日）。区切りはテーマに合わせる。</summary>
    public static (string Year, string MonthDay) DateParts(OverlayTheme theme, DateTime t)
    {
        var ci = CultureInfo.InvariantCulture;
        string md = theme switch
        {
            OverlayTheme.SciFi => t.ToString("MM-dd", ci),
            OverlayTheme.Cyberpunk => t.ToString("MM.dd", ci),
            _ => t.ToString("MM/dd", ci),
        };
        return (t.ToString("yyyy", ci), md);
    }

    /// <summary>
    /// 与えられた行領域に、左側の正方形文字盤と右側の年月日領域を配置する。
    /// 幅が狭く日付領域が確保できない場合は DateArea.Width を 0 にする。
    /// </summary>
    public static (RectangleF Dial, RectangleF DateArea) Layout(RectangleF area, int gap, float minDateWidth = 36f)
    {
        float side = Math.Max(16f, Math.Min(area.Height, area.Width));
        float dialY = area.Top + (area.Height - side) / 2f;
        var dial = new RectangleF(area.Left, dialY, side, side);
        float dateGap = gap * 4f;
        float dateLeft = dial.Right + dateGap;
        float dateWidth = area.Right - dateLeft;
        var date = dateWidth >= minDateWidth
            ? new RectangleF(dateLeft, dial.Top, dateWidth, side)
            : RectangleF.Empty;
        return (dial, date);
    }

    /// <summary>サイバーパンク文字盤の 12 時マーカー（外枠の黄色斜線と同じ角度の平行四辺形 2 本）。</summary>
    public static PointF[][] CyberTwelveMarkers(float cx, float topY, float markerHeight, float barWidth, float barGap)
    {
        float dx = markerHeight * CyberHazardSlope;
        float total = barWidth * 2f + barGap;
        float startX = cx - total / 2f - dx / 2f;
        return
        [
            Parallelogram(startX, topY, barWidth, markerHeight, dx),
            Parallelogram(startX + barWidth + barGap, topY, barWidth, markerHeight, dx),
        ];
    }

    private static PointF[] Parallelogram(float x, float y, float w, float h, float dx) =>
    [
        new(x, y),
        new(x + w, y),
        new(x + w + dx, y + h),
        new(x + dx, y + h),
    ];

    /// <summary>八角形（四隅面取り）の頂点列。標準・SF の外枠と同じ考え方。</summary>
    public static PointF[] OctagonPoints(RectangleF r, float chamfer)
    {
        float c = Math.Clamp(chamfer, 0f, Math.Min(r.Width, r.Height) / 3f);
        float l = r.Left, t = r.Top, ri = r.Right, b = r.Bottom;
        return
        [
            new(l + c, t), new(ri - c, t),
            new(ri, t + c), new(ri, b - c),
            new(ri - c, b), new(l + c, b),
            new(l, b - c), new(l, t + c),
        ];
    }

    /// <summary>サイバーパンク文字盤の非対称面取り（左上・右下を大きく切り欠く）。</summary>
    public static PointF[] CyberDialPoints(RectangleF r, float cut, float smallCut)
    {
        float l = r.Left, t = r.Top, ri = r.Right, b = r.Bottom;
        return
        [
            new(l + cut, t), new(ri - smallCut, t),
            new(ri, t + smallCut), new(ri, b - cut),
            new(ri - cut, b), new(l + smallCut, b),
            new(l, b - smallCut), new(l, t + cut),
        ];
    }
}
