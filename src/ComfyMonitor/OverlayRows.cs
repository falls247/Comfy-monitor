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
    /// <summary>画像プレビューの枠。settings.json では互換のため <c>PreviewEnabled</c> で持つ。</summary>
    Preview = 1 << 8,

    /// <summary>物理ディスクの行（ディスクごとに出し入れする。settings.json の ShowDisks）。</summary>
    Disk = 1 << 9,
    /// <summary>通信量の行（settings.json の ShowNetwork）。</summary>
    Net = 1 << 10,
    /// <summary>Windows の時刻（年月日時分秒）。オーバーレイの一番上に出す（settings.json の ShowClock）。</summary>
    Clock = 1 << 11,
    /// <summary>
    /// タイマーの行（settings.json の ShowTimer。「表示する項目」の「タイマーを表示」）。時刻の行のすぐ下に出す。
    /// </summary>
    Timer = 1 << 12,
    /// <summary>
    /// 時刻アラームのカウントダウン行（settings.json の ClockAlarmAt が設定されている間、タイマーの行のすぐ下に出す）。
    /// </summary>
    ClockAlarm = 1 << 13,

    /// <summary>
    /// いつも出せる文字の行。ディスク（抜き差しで無くなることがある）・通信量・プレビューは含めない。
    /// 窓が空にならないよう、このうち最低 1 行は出す。
    /// </summary>
    Text = Clock | Queue | Last | Eta | Cpu | Mem | Gpu | Vram | Temp,
}

internal static class OverlayRowSet
{
    /// <summary>メニューに並べる順（オーバーレイの上から下と同じ）と、項目名。</summary>
    public static readonly (OverlayRows Row, string Label)[] MenuItems =
    [
        (OverlayRows.Clock, "時刻"),
        (OverlayRows.Queue, "ComfyUI（キュー数）"),
        (OverlayRows.Last, "Last（前回の処理時間）"),
        (OverlayRows.Eta, "ETA（推定終了）"),
        (OverlayRows.Cpu, "CPU 使用率"),
        (OverlayRows.Mem, "メモリ使用量"),
        (OverlayRows.Gpu, "GPU 使用率"),
        (OverlayRows.Vram, "VRAM"),
        (OverlayRows.Temp, "GPU 温度"),
        (OverlayRows.Preview, "画像プレビュー"),
    ];

    /// <summary>
    /// 実際に描く行。文字の行が全部オフ（settings.json を直接編集した場合など）だと、つかんで動かす場所や
    /// 右クリックする場所が分かりにくくなるので、そのときだけ ComfyUI の行を足す（プレビューの有無はそのまま）。
    /// </summary>
    public static OverlayRows Effective(OverlayRows visible) =>
        (visible & OverlayRows.Text) == OverlayRows.None ? visible | OverlayRows.Queue : visible;

    /// <summary>
    /// メニューでオフにできるか。文字の行の最後の 1 行はオフにさせない（プレビューだけの窓にしない）。
    /// プレビューはいつでもオフにできる。
    /// </summary>
    public static bool CanHide(OverlayRows visible, OverlayRows row) =>
        row == OverlayRows.Preview || !visible.HasFlag(row) || (visible & OverlayRows.Text & ~row) != OverlayRows.None;
}
