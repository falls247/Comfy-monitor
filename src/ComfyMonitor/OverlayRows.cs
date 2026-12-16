namespace ComfyMonitor;

/// <summary>オーバーレイに出す行。settings.json では行ごとの bool（<c>ShowQueue</c> など）で持つ。</summary>
[Flags]
internal enum OverlayRows
{
    None = 0,
    Queue = 1 << 0,
    Last = 1 << 1,
    Eta = 1 << 2,
    Cpu = 1 << 3,
    Mem = 1 << 4,
    Gpu = 1 << 5,
    Vram = 1 << 6,
    Temp = 1 << 7,
}

internal static class OverlayRowSet
{
    /// <summary>メニューに並べる順（オーバーレイの上から下と同じ）と、項目名。</summary>
    public static readonly (OverlayRows Row, string Label)[] MenuItems =
    [
        (OverlayRows.Queue, "ComfyUI（キュー数）"),
        (OverlayRows.Last, "Last（前回の処理時間）"),
        (OverlayRows.Eta, "ETA（推定終了）"),
        (OverlayRows.Cpu, "CPU 使用率"),
        (OverlayRows.Mem, "メモリ使用量"),
        (OverlayRows.Gpu, "GPU 使用率"),
        (OverlayRows.Vram, "VRAM"),
        (OverlayRows.Temp, "GPU 温度"),
    ];

    /// <summary>
    /// 実際に描く行。全部オフ（settings.json を直接編集した場合など）だと窓が空になってつかめなくなるので、
    /// そのときだけ ComfyUI の行を出す。
    /// </summary>
    public static OverlayRows Effective(OverlayRows visible) => visible == OverlayRows.None ? OverlayRows.Queue : visible;

    /// <summary>
    /// メニューでオフにできるか。残り 1 行をオフにすると何も出なくなるので、最後の 1 行はオフにさせない。
    /// </summary>
    public static bool CanHide(OverlayRows visible, OverlayRows row) =>
        !visible.HasFlag(row) || (visible & ~row) != OverlayRows.None;
}
