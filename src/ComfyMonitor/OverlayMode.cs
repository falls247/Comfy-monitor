namespace ComfyMonitor;

/// <summary>オーバーレイの表示モード。settings.json では文字列（<c>DisplayMode</c>）で持つ。</summary>
internal enum DisplayMode
{
    /// <summary>「表示する項目」でチェックした行とプレビューを全部出す。</summary>
    Selected,

    /// <summary>CPU と MEM の 2 行だけ（プレビューなし）。マウスを乗せると、ほかの選択項目を足して広げる。</summary>
    Compact,

    /// <summary>タイマーの行だけ（タイマーフォーカス）。</summary>
    TimerOnly,
}

/// <summary>表示モードと、最小表示中にマウスを乗せて広げるときの位置の計算（UI 非依存）。</summary>
internal static class OverlayMode
{
    /// <summary>最小表示で出す行。選択項目のチェックとは関係なく固定。</summary>
    public const OverlayRows CompactRows = OverlayRows.Cpu | OverlayRows.Mem;

    /// <summary>settings.json の文字列を読む。知らない値は選択項目表示にする（設定ファイル全体を壊れた扱いにしない）。</summary>
    public static DisplayMode Parse(string? value) =>
        string.Equals(value?.Trim(), nameof(DisplayMode.Compact), StringComparison.OrdinalIgnoreCase) ? DisplayMode.Compact
        : string.Equals(value?.Trim(), nameof(DisplayMode.TimerOnly), StringComparison.OrdinalIgnoreCase) ? DisplayMode.TimerOnly
        : DisplayMode.Selected;

    public static DisplayMode Toggle(DisplayMode mode) =>
        mode == DisplayMode.Compact ? DisplayMode.Selected : DisplayMode.Compact;

    /// <summary>マウスを乗せたら広げるか。広げるのは最小表示のときだけで、設定（HoverExpand）で止められる。</summary>
    public static bool ExpandsOnHover(DisplayMode mode, bool hoverExpand) => mode == DisplayMode.Compact && hoverExpand;

    /// <summary>
    /// 最小表示で出す行。時刻は設定（ClockInCompact）で足せる。「表示する項目」の時刻のチェックとは別に決める
    /// （最小表示はチェックと関係なく固定の行を出すモードなので）。
    /// </summary>
    public static OverlayRows CompactRowsFor(bool clockInCompact) =>
        clockInCompact ? CompactRows | OverlayRows.Clock : CompactRows;

    /// <summary>
    /// オーバーレイ本体に出す行（プレビューを含むかもこのフラグで決まる）。タイマーの行は、表示が ON ならどのモードでも出し、
    /// タイマーフォーカスではこの行だけを（ON/OFF に関係なく）出す。時刻アラームが設定中なら、タイマーの行の下にカウントダウンを出す。
    /// </summary>
    public static OverlayRows MainRows(DisplayMode mode, OverlayRows selected, bool clockInCompact = false, bool timer = false,
        bool clockAlarm = false)
    {
        if (mode == DisplayMode.TimerOnly)
        {
            return clockAlarm ? OverlayRows.Timer | OverlayRows.ClockAlarm : OverlayRows.Timer;
        }

        var rows = mode == DisplayMode.Compact ? CompactRowsFor(clockInCompact) : OverlayRowSet.Effective(selected);
        if (timer)
        {
            rows |= OverlayRows.Timer;
        }

        if (clockAlarm)
        {
            rows |= OverlayRows.ClockAlarm;
        }

        return rows;
    }

    /// <summary>
    /// 最小表示中にマウスを乗せて広げたときの上端と向き。左右の位置と幅は変えず、高さだけ height にする。
    /// 本体が画面の下半分にあれば上へ（タスクバーの上に置いたとき）、上半分なら下へ広げる。その向きに入らなければ
    /// 逆向き、どちらにも入らなければ画面の中に押し込む（モニターの境目はまたがない）。
    /// </summary>
    public static (int Top, bool Up) Expand(Rectangle compact, int height, Rectangle screen)
    {
        bool fitsUp = compact.Bottom - height >= screen.Top;
        bool fitsDown = compact.Top + height <= screen.Bottom;
        bool lowerHalf = compact.Top + compact.Height / 2 >= screen.Top + screen.Height / 2;
        bool up = lowerHalf ? fitsUp || !fitsDown : !fitsDown && fitsUp;
        int top = up ? compact.Bottom - height : compact.Top;
        return (Math.Clamp(top, screen.Top, Math.Max(screen.Top, screen.Bottom - height)), up);
    }

    /// <summary>
    /// 表示モードを切り替えて大きさが変わったときの左上。画面の下半分にあれば下端を、上半分なら上端を動かさない
    /// （タスクバーの上に置いた最小表示を選択項目表示にしても、画面の下へはみ出したり位置がずれたりしないように）。
    /// </summary>
    public static Point AnchorResize(Rectangle before, Size after, Rectangle screen)
    {
        bool lowerHalf = before.Top + before.Height / 2 >= screen.Top + screen.Height / 2;
        int y = lowerHalf ? before.Bottom - after.Height : before.Top;
        // 横幅が変わるのはタイマーの行の出し入れのとき。右半分にあれば右端を動かさない（戻したとき元の位置になる）
        bool rightHalf = before.Left + before.Width / 2 >= screen.Left + screen.Width / 2;
        int x = rightHalf ? before.Right - after.Width : before.Left;
        return OverlayForm.ClampIntoArea(new Rectangle(new Point(x, y), after), screen);
    }

    /// <summary>
    /// 2 回目のマウスの押下がダブルクリックか。1 回目の押下でウィンドウのドラッグ（システムの移動ループ）に入るため、
    /// Windows のダブルクリック判定に頼らず、押した時刻と画面上の位置で判定する。
    /// </summary>
    public static bool IsDoubleClick(long previousMs, Point previous, long nowMs, Point now, int doubleClickMs, Size doubleClickSize) =>
        nowMs - previousMs <= doubleClickMs
        && Math.Abs(now.X - previous.X) <= doubleClickSize.Width / 2
        && Math.Abs(now.Y - previous.Y) <= doubleClickSize.Height / 2;
}

/// <summary>
/// 続けて押した回数を数える（UI 非依存）。ダブルクリック（表示モードの切り替え）とトリプルクリック（メモ欄）を見分ける。
/// 前の押下から <see cref="OverlayMode.IsDoubleClick"/> の範囲内なら続きとして数え、3 回で区切る（4 回目は新しい 1 回目）。
/// </summary>
internal sealed class ClickCounter
{
    public const int Max = 3;

    private long _lastMs;
    private Point _lastPos;
    private int _count;

    /// <summary>押した回数（1〜3）を返す。</summary>
    public int Press(long nowMs, Point pos, int doubleClickMs, Size doubleClickSize)
    {
        bool chained = _count is > 0 and < Max
            && OverlayMode.IsDoubleClick(_lastMs, _lastPos, nowMs, pos, doubleClickMs, doubleClickSize);
        _count = chained ? _count + 1 : 1;
        _lastMs = nowMs;
        _lastPos = pos;
        return _count;
    }

    /// <summary>数え直す（ダブルクリックを確定した後の押下を、3 回目として数えない）。</summary>
    public void Reset() => _count = 0;
}
