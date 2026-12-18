namespace ComfyMonitor;

/// <summary>プレビューの 1 枚。Image（縮小画像）は PreviewPlaylist が所有し、外した時に破棄する。</summary>
internal sealed record PreviewItem(ImageRef Ref, Bitmap Image) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

/// <summary>
/// スライド表示する画像の並びと、現在の位置（UI 非依存）。
/// 画像はユーザーがいつ削除してもおかしくないので、途中で 1 枚ずつ外せる。項目は、位置ではなく参照で指定する
/// （存在確認を await している間に、並びが変わるため）。
/// </summary>
internal sealed class PreviewPlaylist<T> : IDisposable where T : class, IDisposable
{
    private List<T> _items = [];

    public int Count => _items.Count;

    public int Index { get; private set; }

    /// <summary>Replace のたびに増える。await から戻ったとき、並びが丸ごと入れ替わっていないかの判定に使う。</summary>
    public int Generation { get; private set; }

    public T? Current => _items.Count == 0 ? null : _items[Index];

    /// <summary>
    /// 一巡したら最後の画像で止める（Issue #18）。止めている間も、最後の画像の存在確認は続ける
    /// （Next が今の画像自身を返すので、切り替えのタイマーはそのまま回してよい）。
    /// </summary>
    public bool StopAtLast { get; set; }

    /// <summary>次に表示する候補。1 枚なら今の画像自身。StopAtLast で最後の画像にいるときも今の画像自身。</summary>
    public T? Next => _items.Count == 0 ? null
        : StopAtLast && Index == _items.Count - 1 ? _items[Index]
        : _items[(Index + 1) % _items.Count];

    /// <summary>並びを丸ごと差し替える。古い項目は破棄する。items の所有権はこのクラスに移る。</summary>
    public void Replace(List<T> items)
    {
        var old = _items;
        _items = items;
        Index = 0;
        Generation++;
        old.ForEach(i => i.Dispose());
    }

    /// <summary>指定した項目に移る。もう並びに無ければ false。</summary>
    public bool MoveTo(T item)
    {
        int i = _items.IndexOf(item);
        if (i < 0)
        {
            return false;
        }

        Index = i;
        return true;
    }

    /// <summary>
    /// 項目を外して破棄する。今表示中の項目の位置は保つ（表示中の項目を外した場合は、その次に移る）。
    /// 末尾の表示中の項目を外したときは、StopAtLast なら新しい末尾に、そうでなければ先頭に移る。
    /// </summary>
    public bool Remove(T item)
    {
        int i = _items.IndexOf(item);
        if (i < 0)
        {
            return false;
        }

        _items.RemoveAt(i);
        item.Dispose();
        if (i < Index)
        {
            Index--;
        }

        if (Index >= _items.Count)
        {
            Index = StopAtLast ? Math.Max(0, _items.Count - 1) : 0;
        }

        return true;
    }

    public void Dispose() => Replace([]);
}
