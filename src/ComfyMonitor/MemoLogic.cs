namespace ComfyMonitor;

/// <summary>メモ欄の内容と選択範囲。元に戻す・やり直すときに、文字だけでなくカーソルの位置も戻す。</summary>
internal readonly record struct MemoState(string Text, int SelectionStart, int SelectionLength);

/// <summary>
/// メモ欄の「元に戻す」と「やり直し」の履歴（UI 非依存）。変更する前の状態を積み、古いものから捨てる（既定 20 件）。
/// 続けて入力した文字は 1 件にまとめる（1 文字ずつ戻さなくて済むように）。カット・全消去・貼り付けは 1 回で 1 件。
/// 元に戻した状態はやり直し用に取っておき、新しい変更をしたら捨てる。
/// </summary>
internal sealed class MemoHistory
{
    public const int DefaultCapacity = 20;

    /// <summary>前の入力からこの時間内の入力は、同じ 1 件にまとめる。</summary>
    public const int TypingMergeMs = 1000;

    private readonly List<MemoState> _states = [];
    private readonly Stack<MemoState> _redo = new(); // 元に戻す前の状態。元に戻した分しか積まないので、件数は _capacity を超えない
    private readonly int _capacity;
    private long? _lastTypingMs; // 入力が続いている間の最後の時刻。ボタン操作や元に戻した後は null

    public MemoHistory(int capacity = DefaultCapacity) => _capacity = Math.Max(1, capacity);

    public int Count => _states.Count;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>カット・全消去・貼り付けの前の状態を積む。次の入力は、これとまとめない。</summary>
    public void PushAction(MemoState before)
    {
        _redo.Clear();
        Push(before);
        _lastTypingMs = null;
    }

    /// <summary>文字を入力する前の状態を積む。前の入力から <see cref="TypingMergeMs"/> 以内なら積まない（まとめる）。</summary>
    public void PushTyping(MemoState before, long nowMs)
    {
        _redo.Clear();
        bool merge = _lastTypingMs is long last && nowMs - last <= TypingMergeMs;
        _lastTypingMs = nowMs;
        if (!merge)
        {
            Push(before);
        }
    }

    /// <summary>1 つ前の状態を取り出し、今の状態をやり直し用に取っておく。履歴が空なら false。</summary>
    public bool TryUndo(MemoState current, out MemoState state)
    {
        _lastTypingMs = null; // 戻した後の入力は、新しい 1 件にする
        if (_states.Count == 0)
        {
            state = default;
            return false;
        }

        state = _states[^1];
        _states.RemoveAt(_states.Count - 1);
        _redo.Push(current);
        return true;
    }

    /// <summary>最後に元に戻した変更をやり直した状態を取り出す。やり直すものが無ければ false。</summary>
    public bool TryRedo(MemoState current, out MemoState state)
    {
        _lastTypingMs = null; // やり直した後の入力は、新しい 1 件にする
        if (!_redo.TryPop(out state))
        {
            return false;
        }

        _states.Add(current);
        return true;
    }

    private void Push(MemoState before)
    {
        if (_states.Count > 0 && _states[^1].Text == before.Text)
        {
            return; // 文字が同じなら戻しても何も変わらない
        }

        _states.Add(before);
        if (_states.Count > _capacity)
        {
            _states.RemoveAt(0);
        }
    }
}

/// <summary>メモ欄の位置とボタンの対象（UI 非依存）。</summary>
internal static class MemoLayout
{
    /// <summary>
    /// オーバーレイの上か下にメモ欄を置く。幅と左端はオーバーレイと同じ。最小表示でマウスを乗せて広げるとき
    /// （<see cref="OverlayMode.Expand"/>）と同じく、オーバーレイが画面の下半分なら上（タスクバーの上に置いたとき）、上半分なら下。
    /// その向きに入らず、逆向きのほうが広ければ逆向きにする。入る高さが足りなければ縮める（minHeight 未満にはしない）。
    /// </summary>
    public static (Rectangle Bounds, bool Above) Place(Rectangle overlay, int height, Rectangle screen, int minHeight)
    {
        int spaceAbove = overlay.Top - screen.Top;
        int spaceBelow = screen.Bottom - overlay.Bottom;
        bool lowerHalf = overlay.Top + overlay.Height / 2 >= screen.Top + screen.Height / 2;
        bool above = lowerHalf
            ? spaceAbove >= height || spaceAbove >= spaceBelow
            : !(spaceBelow >= height || spaceBelow >= spaceAbove);
        int room = above ? spaceAbove : spaceBelow;
        int h = Math.Max(minHeight, Math.Min(height, room));
        int top = above ? overlay.Top - h : overlay.Bottom;
        top = Math.Clamp(top, screen.Top, Math.Max(screen.Top, screen.Bottom - h));
        return (new Rectangle(overlay.Left, top, overlay.Width, h), above);
    }

    /// <summary>倍率 1 で持っている高さを、今の倍率で画面に出す高さにする。</summary>
    public static int ScaledHeight(int baseHeight, double scale) => (int)Math.Round(baseHeight * scale);

    /// <summary>画面に出ている高さ（ドラッグの結果）を、倍率 1 の値に戻す（保存用）。</summary>
    public static int BaseHeight(int shownHeight, double scale, int minBase) =>
        Math.Max(minBase, (int)Math.Round(shownHeight / (scale > 0 ? scale : 1.0)));

    /// <summary>ドラッグで変えた高さ。上に置いたときは上端を、下に置いたときは下端をつかんでいる。</summary>
    public static int DraggedHeight(int startHeight, int startY, int currentY, bool above, int minHeight) =>
        Math.Max(minHeight, startHeight + (above ? startY - currentY : currentY - startY));

    /// <summary>
    /// オーバーレイの行に出すメモ欄のボタンの位置。行の右端から、行の高さの正方形を gap 空けて左へ並べる。
    /// 戻り値は count 個で、[0] が一番右。
    /// </summary>
    public static Rectangle[] ButtonRects(Rectangle row, int count, int gap)
    {
        int size = row.Height;
        var rects = new Rectangle[count];
        int x = row.Right;
        for (int i = 0; i < count; i++)
        {
            x -= size;
            rects[i] = new Rectangle(x, row.Top, size, size);
            x -= gap;
        }

        return rects;
    }

    /// <summary>
    /// ボタンを置く行の文字がボタンにかかるか。かかるなら、オーバーレイにボタン用の行を 1 行足す。
    /// バーは行の幅いっぱいに敷くので判定に入れない（入れると、どの行にも置けなくなる）。ボタンは下地を塗ってバーの上に描く。
    /// </summary>
    /// <param name="textRight">行の文字の右端。</param>
    /// <param name="buttonsLeft">一番左のボタンの左端。</param>
    /// <param name="margin">文字とボタンの間に空ける幅。</param>
    public static bool ButtonsNeedOwnRow(int textRight, int buttonsLeft, int margin) => textRight + margin > buttonsLeft;

    /// <summary>
    /// 細いスクロールバーのつまみの上端と高さ。全部の行が見えていれば null（バーを出さない）。
    /// </summary>
    public static (int Top, int Height)? ScrollThumb(int firstVisible, int lineCount, int visibleRows, int trackHeight, int minThumb)
    {
        if (visibleRows <= 0 || lineCount <= visibleRows || trackHeight <= 0)
        {
            return null;
        }

        int h = Math.Clamp(trackHeight * visibleRows / lineCount, Math.Min(minThumb, trackHeight), trackHeight);
        int maxFirst = lineCount - visibleRows;
        int top = (trackHeight - h) * Math.Clamp(firstVisible, 0, maxFirst) / maxFirst;
        return (top, h);
    }

    /// <summary>スクロールバーの y（つまみの中心を合わせる位置）から、先頭に出す行。</summary>
    public static int FirstLineAt(int y, int lineCount, int visibleRows, int trackHeight, int thumbHeight)
    {
        int maxFirst = Math.Max(0, lineCount - visibleRows);
        int span = trackHeight - thumbHeight;
        if (maxFirst == 0 || span <= 0)
        {
            return 0;
        }

        double f = Math.Clamp((y - thumbHeight / 2.0) / span, 0, 1);
        return (int)Math.Round(f * maxFirst);
    }

    /// <summary>
    /// コピー・カットの対象。選んでいれば選んだ部分、何も選んでいなければ全文。
    /// 戻り値の Start と Length は、カットで消す範囲。
    /// </summary>
    public static (string Text, int Start, int Length) Target(string text, int selectionStart, int selectionLength)
    {
        if (selectionLength > 0 && selectionStart >= 0 && selectionStart + selectionLength <= text.Length)
        {
            return (text.Substring(selectionStart, selectionLength), selectionStart, selectionLength);
        }

        return (text, 0, text.Length);
    }
}
