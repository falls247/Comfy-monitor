using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// 常に最前面・枠なし・半透明の小型表示。各行を自前で描画し、使用率のある行は背景にバーを敷く。
/// 左ドラッグで移動、クリックで前面化した後 Ctrl+ホイールで拡大縮小、右クリックでトレイと同じメニュー。
/// </summary>
internal sealed class OverlayForm : Form
{
    private static readonly Color Normal = Color.Gainsboro;
    private static readonly Color Dim = Color.Gray;
    private static readonly Color Warn = Color.Orange;
    private static readonly Color Danger = Color.OrangeRed;
    private static readonly Color Background = Color.FromArgb(24, 24, 28);
    private static readonly Color BarTrack = Color.FromArgb(40, 40, 46);

    private const float BaseFontSize = 10f;
    private const int RowChars = 30; // 等幅フォントで幅を固定し、値の変化で窓が伸び縮みしないようにする
    internal const double MinScale = 0.6;
    internal const double MaxScale = 3.0;

    /// <summary>1 行分の表示内容。Fraction が null の行はバーを描かない。</summary>
    private readonly record struct Row(string Text, Color TextColor, double? Fraction, Color BarColor);

    private Row[] _rows = [];
    private double _scale;
    private Font _font;

    public event EventHandler<Point>? LocationCommitted;
    public event EventHandler<double>? ScaleCommitted;

    public OverlayForm(AppSettings settings, ContextMenuStrip menu)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Background;
        Opacity = settings.OverlayOpacity;
        ContextMenuStrip = menu;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        _scale = ClampScale(settings.OverlayScale);
        _font = MakeFont(_scale);
        UpdateView(null, null, null, settings.TempWarnC);
        Location = InitialLocation(settings, Size);
    }

    // Alt+Tab に出さない（ツールウィンドウ扱い）。
    // Ctrl+ホイールを受けるためにクリックで前面化できる必要があるので WS_EX_NOACTIVATE は付けない
    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x80;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    // 表示したときにフォーカスは奪わない（クリックしたときだけ前面化）
    protected override bool ShowWithoutActivation => true;

    public void UpdateView(int? queue, LastRunInfo? last, GpuSnapshot? gpu, int tempWarnC)
    {
        var rows = new List<Row>(5);

        rows.Add(queue is int q
            ? new Row($"ComfyUI  Queue: {q}", q > 0 ? Color.LightSkyBlue : Normal, null, default)
            : new Row("ComfyUI: 未接続", Dim, null, default));

        rows.Add(new Row($"Last : {Format.LastRun(last)}", last?.Status == "error" ? Danger : Normal, null, default));

        if (gpu is GpuSnapshot g)
        {
            rows.Add(new Row($"GPU  : {g.UtilPercent,3}%", Normal, g.UtilPercent / 100.0, Color.FromArgb(30, 90, 160)));
            rows.Add(new Row(
                $"VRAM : {Format.Gb(g.MemUsed)} / {Format.Gb(g.MemTotal)} GB ({g.MemPercent:0}%)",
                g.MemPercent >= 95 ? Warn : Normal,
                g.MemPercent / 100.0,
                g.MemPercent >= 95 ? Color.FromArgb(150, 90, 20) : Color.FromArgb(90, 60, 150)));
            Color tc = TempColor(g.TempC, tempWarnC);
            rows.Add(new Row($"Temp : {g.TempC,3}°C", tc, g.TempC / 100.0, TempBarColor(g.TempC, tempWarnC)));
        }
        else
        {
            rows.Add(new Row("GPU  : N/A", Dim, null, default));
            rows.Add(new Row("VRAM : N/A", Dim, null, default));
            rows.Add(new Row("Temp : N/A", Dim, null, default));
        }

        _rows = [.. rows];
        ApplyLayout();
        Invalidate();
    }

    internal static Color TempColor(uint tempC, int warnC) =>
        tempC >= warnC + 5 ? Danger : tempC >= warnC ? Warn : Normal;

    private static Color TempBarColor(uint tempC, int warnC) =>
        tempC >= warnC + 5 ? Color.FromArgb(160, 45, 30)
        : tempC >= warnC ? Color.FromArgb(150, 95, 20)
        : Color.FromArgb(30, 120, 90);

    /// <summary>Ctrl+ホイール 1 ノッチ（120）ごとに 10% ずつ拡大・縮小する。</summary>
    internal static double NextScale(double current, int wheelDelta)
    {
        double steps = wheelDelta / 120.0;
        return ClampScale(Math.Round(current * Math.Pow(1.1, steps), 2));
    }

    internal static double ClampScale(double s) =>
        double.IsFinite(s) ? Math.Clamp(s, MinScale, MaxScale) : 1.0;

    // ---- 描画とレイアウト ----

    private static Font MakeFont(double scale) => new("Consolas", (float)(BaseFontSize * scale));

    private int Pad => (int)Math.Round(6 * _scale);

    private int RowHeight => _font.Height + (int)Math.Round(4 * _scale);

    private void ApplyLayout()
    {
        int textWidth = TextRenderer.MeasureText(new string('0', RowChars), _font).Width;
        var size = new Size(textWidth + Pad * 2, RowHeight * _rows.Length + Pad * 2 - (int)Math.Round(2 * _scale));
        if (ClientSize != size)
        {
            ClientSize = size;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Background);
        int pad = Pad;
        int rowH = RowHeight;
        int barW = ClientSize.Width - pad * 2;
        int gap = Math.Max(1, (int)Math.Round(2 * _scale));

        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var rect = new Rectangle(pad, pad + i * rowH, barW, rowH - gap);

            if (row.Fraction is double f)
            {
                using var track = new SolidBrush(BarTrack);
                g.FillRectangle(track, rect);
                int w = (int)Math.Round(barW * Math.Clamp(f, 0, 1));
                if (w > 0)
                {
                    using var bar = new SolidBrush(row.BarColor);
                    g.FillRectangle(bar, rect with { Width = w });
                }
            }

            var textRect = rect with { X = rect.X + gap * 2, Width = rect.Width - gap * 2 };
            TextRenderer.DrawText(g, row.Text, _font, textRect, row.TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }

    // ---- 拡大縮小 ----

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) == 0 || e.Delta == 0)
        {
            return;
        }

        double next = NextScale(_scale, e.Delta);
        if (next == _scale)
        {
            return;
        }

        _scale = next;
        var old = _font;
        _font = MakeFont(_scale);
        old.Dispose();
        ApplyLayout();
        KeepOnScreen();
        Invalidate();
        ScaleCommitted?.Invoke(this, _scale);
    }

    /// <summary>拡大で画面外にはみ出したら、作業領域の中へ押し戻す。</summary>
    private void KeepOnScreen()
    {
        var wa = Screen.FromControl(this).WorkingArea;
        int x = Math.Clamp(Left, wa.Left, Math.Max(wa.Left, wa.Right - Width));
        int y = Math.Clamp(Top, wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
        if (x != Left || y != Top)
        {
            Location = new Point(x, y);
            LocationCommitted?.Invoke(this, Location);
        }
    }

    // ---- 位置 ----

    private static Point InitialLocation(AppSettings s, Size size)
    {
        if (s.OverlayX is int x && s.OverlayY is int y)
        {
            var p = new Point(x, y);
            // モニター構成が変わって画面外になった場合は既定位置へ戻す
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(p)))
            {
                return p;
            }
        }

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        return new Point(wa.Right - size.Width - 20, wa.Bottom - size.Height - 20);
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        Activate(); // Ctrl+ホイールを受け取れるよう前面化する
        const int WM_NCLBUTTONDOWN = 0xA1;
        const int HTCAPTION = 0x2;
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero); // ドラッグ終了まで戻らない
        LocationCommitted?.Invoke(this, Location);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _font.Dispose();
        }

        base.Dispose(disposing);
    }
}
