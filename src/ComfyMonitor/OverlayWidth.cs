namespace ComfyMonitor;

/// <summary>
/// オーバーレイの横幅（右端の枠のドラッグで変える）。幅は等幅フォントの文字数で持つ（settings.json の OverlayWidthChars）。
/// 文字数で持つのは、拡大率（Ctrl+ホイール）や DPI が変わっても同じ見た目の幅を保ち、文字の途中で切れないようにするため。
/// 0 は既定の幅（UI 非依存）。
/// </summary>
internal static class OverlayWidth
{
    public const int DefaultChars = 30;
    public const int MinChars = 12;
    public const int MaxChars = 80;

    /// <summary>settings.json の値の補正。0（既定）はそのまま、それ以外は範囲に収める。</summary>
    public static int Normalize(int chars) => chars == 0 ? 0 : Math.Clamp(chars, MinChars, MaxChars);

    /// <summary>実際に使う文字数。</summary>
    public static int Effective(int chars) => chars == 0 ? DefaultChars : Normalize(chars);

    /// <summary>
    /// ドラッグ中の文字数。押した時点の文字数に、カーソルの移動量（ピクセル）を 1 文字の幅で割った分を足す。
    /// 1 文字単位で動かすので、文字の途中で切れる幅にはならない。
    /// </summary>
    public static int Drag(int startChars, int dx, double charPx) =>
        charPx > 0 && double.IsFinite(charPx)
            ? Math.Clamp(startChars + (int)Math.Round(dx / charPx), MinChars, MaxChars)
            : startChars;

    /// <summary>右端の枠（掴める範囲）か。grip は右端からの幅（ピクセル）。</summary>
    public static bool IsRightEdge(int x, int width, int grip) => x >= width - grip && x < width;
}
