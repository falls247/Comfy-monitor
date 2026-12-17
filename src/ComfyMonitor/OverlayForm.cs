using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// 常に最前面・枠なしの小型表示。各行を自前で描画し、使用率のある行は背景にバーを敷く。
/// プレビューが ON なら下に正方形の枠を足し、直近のプロンプトの画像を一定間隔で切り替える。
/// 左ドラッグで移動、クリックで前面化した後 Ctrl+ホイールで拡大縮小・Alt+ホイールで透過度の変更、右クリックでトレイと同じメニュー。
///
/// 透過：行の部分だけを OverlayOpacity で半透明にし、プレビュー画像は不透明にするため、Form.Opacity は使わない。
/// レイヤードウィンドウ（WS_EX_LAYERED）に、ピクセルごとのα値を持つビットマップを UpdateLayeredWindow で渡す。
/// そのため OnPaint は使わず、描画は Render() に集約している。Invalidate() は効かないので、Render() を呼ぶこと。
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
    internal const double MinScale = 0.5; // 標準（1.0）の半分。タスクバーの高さに収まるように
    internal const double MaxScale = 3.0;

    /// <summary>
    /// 1 行分の表示内容。BarKey が null の行はバーを描かない。バーの長さは _bars が滑らかに追従させる。
    /// GradientBar が true の行は、BarColor を使わず、表示中の長さに応じて青→赤のグラデーション色で塗る。
    /// </summary>
    private readonly record struct Row(string Text, Color TextColor, string? BarKey, Color BarColor, bool GradientBar = false);

    private Row[] _rows = [];

    // バーの色。ETA（青緑）・GPU（青）・VRAM（紫）と見分けられる色にする
    private static readonly Color CpuBarColor = Color.FromArgb(160, 95, 25);  // 橙
    private static readonly Color MemBarColor = Color.FromArgb(150, 50, 110); // 桃
    private int _tempBarMinC;
    private int _tempBarMaxC;
    private double _opacity; // 行部分の不透明度（MinOpacity〜1.0）。Alt+ホイールで変わる。プレビューは常に不透明
    private byte RowAlpha => (byte)Math.Round(_opacity * 255);
    internal const double MinOpacity = 0.2;

    // バーのアニメーション。動いている間だけ約 60fps で再描画する
    private readonly BarAnimator _bars = new();
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 16 };
    private readonly System.Diagnostics.Stopwatch _animClock = new();
    private double _scale;
    private Font _font;

    // プレビュー。画像はユーザーがいつ削除してもおかしくないので、切り替えの直前に存在を確かめ、消えていれば外す
    private readonly System.Windows.Forms.Timer _slideTimer = new();

    // 画面構成が変わった後、落ち着いてから位置を確かめるための 1 回だけのタイマー（WM_DISPLAYCHANGE で起こす）
    private readonly System.Windows.Forms.Timer _displayTimer = new() { Interval = 1000 };
    private readonly PreviewPlaylist<PreviewItem> _playlist = new();
    private Func<ImageRef, Task<bool?>>? _imageExists;
    private bool _checkingSlide;
    private bool _previewEnabled;
    private string _previewMessage = "画像なし";

    // プレビュー枠の描画結果のキャッシュ。バーのアニメーション中に、毎フレーム画像を縮小描画しないようにする
    private Bitmap? _previewLayer;
    private bool _previewDirty = true;

    public event EventHandler<Point>? LocationCommitted;
    public event EventHandler<double>? ScaleCommitted;
    public event EventHandler<double>? OpacityCommitted;

    public OverlayForm(AppSettings settings, ContextMenuStrip menu)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        ContextMenuStrip = menu;

        _opacity = ClampOpacity(settings.OverlayOpacity);
        _scale = ClampScale(settings.OverlayScale);
        _tempBarMinC = settings.TempBarMinC;
        _tempBarMaxC = settings.TempBarMaxC;
        _font = MakeFont(_scale);
        _previewEnabled = settings.PreviewEnabled;
        _slideTimer.Interval = (int)Math.Round(settings.PreviewIntervalSec * 1000);
        _slideTimer.Tick += async (_, _) => await AdvanceSlideAsync();
        _bars.TimeConstantMs = BarAnimator.TimeConstantFor(settings.PollIntervalMs);
        _animTimer.Tick += (_, _) => AnimateBars();
        _displayTimer.Tick += (_, _) => OnDisplayChanged();
        UpdateView(null, null, null, null, settings.TempWarnC, null, false, DateTimeOffset.Now,
            default, settings.GetVisibleRows());
        Location = InitialLocation(settings, Size);
        KeepOnScreen(); // 保存位置のままだとプレビュー分の高さで画面外にはみ出すことがある
    }

    // Alt+Tab に出さない（ツールウィンドウ扱い）。ピクセルごとの透過のためレイヤードウィンドウにする。
    // Ctrl+ホイールを受けるためにクリックで前面化できる必要があるので WS_EX_NOACTIVATE は付けない
    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x80;
            const int WS_EX_LAYERED = 0x80000;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_LAYERED;
            return cp;
        }
    }

    // Alt+ホイールで透過度を変えた後に Alt を離すと、システムメニューのキー操作モード（SC_KEYMENU）に入り、
    // 次のキー入力を奪ってしまう。メニューは右クリックで出すので、Alt 単独の操作は捨てる
    protected override void WndProc(ref Message m)
    {
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_KEYMENU = 0xF100;
        if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam & 0xFFF0) == SC_KEYMENU)
        {
            return;
        }

        // モニターの抜き差し・解像度や配置の変更。外したモニターの座標に取り残されると、表示しても見えなくなる。
        // 変更直後は Windows がウィンドウを並べ直している途中で、通知も続けて来るので、落ち着いてから位置を確かめる
        const int WM_DISPLAYCHANGE = 0x007E;
        if (m.Msg == WM_DISPLAYCHANGE)
        {
            _displayTimer.Stop();
            _displayTimer.Start();
        }

        // ほかのプログラムや Windows が閉じさせようとしたときの手がかり（終了時の Close() でも WM_CLOSE は来る）
        const int WM_CLOSE = 0x0010;
        const int WM_QUERYENDSESSION = 0x0011;
        const int WM_ENDSESSION = 0x0016;
        if (m.Msg is WM_CLOSE or WM_QUERYENDSESSION or WM_ENDSESSION)
        {
            string name = m.Msg switch { WM_CLOSE => "WM_CLOSE", WM_QUERYENDSESSION => "WM_QUERYENDSESSION", _ => "WM_ENDSESSION" };
            AppLog.Write($"overlay: {name} wParam=0x{(long)m.WParam:X} lParam=0x{(long)m.LParam:X}");
        }

        base.WndProc(ref m);
    }

    // 表示したときにフォーカスは奪わない（クリックしたときだけ前面化）
    protected override bool ShowWithoutActivation => true;

    /// <param name="coolThresholdC">冷却完了の通知が ON なら、そのしきい値（°C）。OFF なら null。</param>
    /// <param name="coolWaiting">キュー完了後、冷却を待っている最中なら true。</param>
    /// <param name="now">キューが空のときに「完了から何分経ったか」を出すための現在時刻。</param>
    /// <param name="sys">CPU とメモリの値。</param>
    /// <param name="visible">出す行。全部オフなら ComfyUI の行だけ出す（<see cref="OverlayRowSet.Effective"/>）。</param>
    public void UpdateView(int? queue, LastRunInfo? last, EtaInfo? eta, GpuSnapshot? gpu, int tempWarnC, int? coolThresholdC,
        bool coolWaiting, DateTimeOffset now, SystemSnapshot sys, OverlayRows visible)
    {
        visible = OverlayRowSet.Effective(visible);
        var rows = new List<Row>(8);

        if (visible.HasFlag(OverlayRows.Queue))
        {
            rows.Add(queue is int q
                ? new Row($"ComfyUI  Queue: {q}", q > 0 ? Color.LightSkyBlue : Normal, null, default)
                : new Row("ComfyUI: 未接続", Dim, null, default));
        }

        if (visible.HasFlag(OverlayRows.Last))
        {
            rows.Add(new Row($"Last : {Format.LastRun(last)}", last?.Status == "error" ? Danger : Normal, null, default));
        }

        // バーの目標値は、行を出さないときも更新する（表示に戻したとき、古い長さから伸び縮みしないように）
        // ETA の行のバーは、実行中の 1 件の推定進み具合。キューが空なら 0 に戻す
        _bars.SetTarget("eta", eta?.CurrentProgress ?? 0);
        if (visible.HasFlag(OverlayRows.Eta))
        {
            if (eta is not null)
            {
                rows.Add(new Row($"ETA  : {Format.Eta(eta)}", Color.LightSkyBlue, "eta", Color.FromArgb(25, 95, 120)));
            }
            else if (queue == 0 && last?.EndedAt is DateTimeOffset ended)
            {
                // キューが空なら、最後のプロンプトが終わってからの経過時間を出す（GPU を休ませた時間の目安）
                rows.Add(new Row($"ETA  : {Format.SinceFinished(ended, now)}", Normal, null, default));
            }
            else
            {
                rows.Add(new Row("ETA  : --", Dim, null, default));
            }
        }

        // CPU とメモリは GPU の行の上に出す
        _bars.SetTarget("cpu", (sys.CpuPercent ?? 0) / 100.0);
        if (visible.HasFlag(OverlayRows.Cpu))
        {
            // クロックは使用率の後ろに出す（例：「CPU  :  12%  4.6 GHz」）。取れなければ使用率だけ
            string clock = sys.CpuGhz is double ghz ? $"  {ghz:0.0} GHz" : "";
            rows.Add(sys.CpuPercent is double cpu
                ? new Row($"CPU  : {cpu,3:0}%{clock}", Normal, "cpu", CpuBarColor)
                : new Row("CPU  : --", Dim, null, default));
        }

        _bars.SetTarget("mem", sys.MemPercent / 100.0);
        if (visible.HasFlag(OverlayRows.Mem))
        {
            rows.Add(sys.MemTotal > 0
                ? new Row(
                    $"MEM  : {Format.Gb(sys.MemUsed)} / {Format.Gb(sys.MemTotal)} GB ({sys.MemPercent:0}%)",
                    sys.MemPercent >= 90 ? Warn : Normal,
                    "mem",
                    sys.MemPercent >= 90 ? Color.FromArgb(150, 90, 20) : MemBarColor)
                : new Row("MEM  : N/A", Dim, null, default));
        }

        if (gpu is GpuSnapshot g)
        {
            _bars.SetTarget("gpu", g.UtilPercent / 100.0);
            _bars.SetTarget("vram", g.MemPercent / 100.0);
            _bars.SetTarget("temp", TempFraction(g.TempC, _tempBarMinC, _tempBarMaxC));
        }

        if (visible.HasFlag(OverlayRows.Gpu))
        {
            rows.Add(gpu is GpuSnapshot gu
                ? new Row($"GPU  : {gu.UtilPercent,3}%", Normal, "gpu", Color.FromArgb(30, 90, 160))
                : new Row("GPU  : N/A", Dim, null, default));
        }

        if (visible.HasFlag(OverlayRows.Vram))
        {
            rows.Add(gpu is GpuSnapshot gv
                ? new Row(
                    $"VRAM : {Format.Gb(gv.MemUsed)} / {Format.Gb(gv.MemTotal)} GB ({gv.MemPercent:0}%)",
                    gv.MemPercent >= 95 ? Warn : Normal,
                    "vram",
                    gv.MemPercent >= 95 ? Color.FromArgb(150, 90, 20) : Color.FromArgb(90, 60, 150))
                : new Row("VRAM : N/A", Dim, null, default));
        }

        if (visible.HasFlag(OverlayRows.Temp))
        {
            if (gpu is GpuSnapshot gt)
            {
                Color tc = TempColor(gt.TempC, tempWarnC);
                // 通知する温度は常に出す（設定を変えたことが画面で分かるように）。待っている間は「冷却待ち」にする
                string cooling = coolThresholdC is int c ? (coolWaiting ? $"  冷却待ち <{c}°C" : $"  通知 <{c}°C") : "";
                rows.Add(new Row($"Temp : {gt.TempC,3}°C{cooling}", tc, "temp", default, GradientBar: true));
            }
            else
            {
                rows.Add(new Row("Temp : N/A", Dim, null, default));
            }
        }

        _rows = [.. rows];
        ApplyLayout();
        if (_bars.IsAnimating && !_animTimer.Enabled)
        {
            _animClock.Restart();
            _animTimer.Start();
        }

        Render();
    }

    /// <summary>更新間隔が変わったら、バーの追従速度も合わせる。</summary>
    public void SetPollInterval(int pollIntervalMs) => _bars.TimeConstantMs = BarAnimator.TimeConstantFor(pollIntervalMs);

    /// <summary>プレビュー画像の切り替え間隔を変える。</summary>
    public void SetSlideInterval(double seconds) => _slideTimer.Interval = Math.Max(100, (int)Math.Round(seconds * 1000));

    private void AnimateBars()
    {
        double dt = _animClock.Elapsed.TotalMilliseconds;
        _animClock.Restart();
        if (!_bars.Step(dt))
        {
            _animTimer.Stop();
        }

        Render();
    }

    // ---- 設定の反映（settings.json を外部で編集したとき） ----

    public void SetOpacity(double opacity)
    {
        _opacity = ClampOpacity(opacity);
        Render();
    }

    public void SetScale(double scale) => ApplyScale(ClampScale(scale), raiseEvent: false);

    public void SetTempBarRange(int minC, int maxC)
    {
        _tempBarMinC = minC;
        _tempBarMaxC = maxC; // バーの長さは次の UpdateView で目標値が変わり、滑らかに追従する
    }

    public void MoveTo(Point location)
    {
        if (Location == location)
        {
            return;
        }

        Location = location;
        KeepOnScreen();
        Render();
    }

    // ---- プレビュー ----

    public void SetPreviewEnabled(bool enabled)
    {
        _previewEnabled = enabled;
        if (!enabled)
        {
            SetPreviewImages([], "画像なし", null);
        }

        ApplyLayout();
        KeepOnScreen();
        Render();
    }

    /// <summary>
    /// 表示する画像を差し替える。items の所有権はこのフォームに移る。
    /// imageExists は切り替え前の存在確認に使う（true＝ある、false＝削除された、null＝分からないので残す）。
    /// </summary>
    public void SetPreviewImages(List<PreviewItem> items, string emptyMessage, Func<ImageRef, Task<bool?>>? imageExists)
    {
        _playlist.Replace(items);
        _imageExists = imageExists;
        _previewMessage = emptyMessage;
        // 1 枚だけのときも、削除を検知するためにタイマーを回す
        _slideTimer.Enabled = _previewEnabled && items.Count > 0;
        _previewDirty = true;
        Render();
    }

    /// <summary>プレビュー枠に表示する文言だけを変える（読み込み中など）。画像は消さない。</summary>
    public void SetPreviewMessage(string message)
    {
        _previewMessage = message;
        if (_playlist.Count == 0)
        {
            _previewDirty = true;
            Render();
        }
    }

    /// <summary>
    /// 次の画像へ進む。進む前に存在を確かめ、削除されていれば外して、その次を確かめる。
    /// 1 枚だけのときは、今の画像がまだあるかだけを確かめる。
    /// </summary>
    private async Task AdvanceSlideAsync()
    {
        if (_checkingSlide || _playlist.Count == 0)
        {
            return;
        }

        _checkingSlide = true;
        int generation = _playlist.Generation;
        bool changed = false;
        try
        {
            for (int attempts = _playlist.Count; attempts > 0 && _playlist.Count > 0; attempts--)
            {
                var candidate = _playlist.Next!;
                bool? exists = _imageExists is null ? null : await _imageExists(candidate.Ref);
                if (generation != _playlist.Generation || IsDisposed)
                {
                    return; // 待っている間に、新しいプロンプトの画像に差し替わった
                }

                if (exists == false)
                {
                    _playlist.Remove(candidate);
                    changed = true;
                    continue;
                }

                changed |= _playlist.Current != candidate;
                _playlist.MoveTo(candidate);
                break;
            }

            if (_playlist.Count == 0)
            {
                _slideTimer.Stop();
                _previewMessage = "画像は削除された";
                changed = true;
            }
        }
        finally
        {
            _checkingSlide = false;
        }

        if (changed)
        {
            _previewDirty = true;
            Render();
        }
    }

    internal static Color TempColor(uint tempC, int warnC) =>
        tempC >= warnC + 5 ? Danger : tempC >= warnC ? Warn : Normal;

    /// <summary>温度をバーの長さ（0〜1）に変換する。minC 以下は 0、maxC 以上は 1。</summary>
    internal static double TempFraction(uint tempC, int minC, int maxC) =>
        maxC <= minC ? 0 : Math.Clamp((tempC - (double)minC) / (maxC - minC), 0, 1);

    /// <summary>
    /// 0（青）→ 0.5（緑）→ 1（赤）と色相を回す。白文字が読めるように、明度は低めにする。
    /// 表示中（アニメーション中）の長さから色を決めるので、色も長さと一緒に滑らかに変わる。
    /// </summary>
    internal static Color HeatColor(double fraction)
    {
        double hue = 240 * (1 - Math.Clamp(fraction, 0, 1)); // 240°=青, 120°=緑, 0°=赤
        return FromHsv(hue, 0.85, 0.62);
    }

    private static Color FromHsv(double hue, double sat, double val)
    {
        double c = val * sat;
        double hp = hue / 60.0;
        double x = c * (1 - Math.Abs(hp % 2 - 1));
        (double r, double g, double b) = hp switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        double m = val - c;
        return Color.FromArgb(ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static int ToByte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);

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

    private int Gap => Math.Max(1, (int)Math.Round(2 * _scale));

    private int RowHeight => _font.Height + (int)Math.Round(4 * _scale);

    private int RowsBottom => Pad + _rows.Length * RowHeight - Gap;

    private Rectangle PreviewBox
    {
        get
        {
            int top = RowsBottom + Pad;
            return new Rectangle(Pad, top, ClientSize.Width - Pad * 2, ClientSize.Height - top - Pad);
        }
    }

    private void ApplyLayout()
    {
        int textWidth = TextRenderer.MeasureText(new string('0', RowChars), _font).Width;
        int height = RowHeight * _rows.Length + Pad * 2 - (int)Math.Round(2 * _scale);
        if (_previewEnabled)
        {
            height += textWidth + Pad; // 行と同じ幅の正方形の枠
        }

        var size = new Size(textWidth + Pad * 2, height);
        if (ClientSize != size)
        {
            ClientSize = size;
            _previewDirty = true;
        }
    }

    // レイヤードウィンドウでは WM_PAINT の描画は画面に出ない。描画は Render() で行う
    protected override void OnPaint(PaintEventArgs e) { }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
        {
            KeepOnScreen(); // 隠している間にモニターが変わっていても、表示したら必ず画面の中に出す
        }

        Render(); // 非表示の間は描画していないので、表示した時に最新の状態を描く
    }

    private void OnDisplayChanged()
    {
        _displayTimer.Stop();
        var before = Location;
        KeepOnScreen();
        AppLog.Write(before == Location
            ? $"overlay: 画面構成が変わった（位置 {Location.X},{Location.Y} のまま）"
            : $"overlay: 画面構成が変わったので画面内へ移した（{before.X},{before.Y} -> {Location.X},{Location.Y}）");
        Render();
    }

    // DPI の違うモニターへ移ると、WinForms が Windows の提案する大きさへウィンドウを変える。
    // レイヤードウィンドウの大きさは自前のレイアウトで決めるので、元に戻してから画面内に収める
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyLayout();
        KeepOnScreen();
        Render();
    }

    /// <summary>全体を 32bit ARGB のビットマップに描き、UpdateLayeredWindow で画面に出す。</summary>
    private void Render()
    {
        if (!IsHandleCreated || !Visible || IsDisposed || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        using var frame = RenderFrame();
        LayeredWindow.Update(this, frame);
    }

    /// <summary>画面に出す 1 フレームを 32bit ARGB で描く。表示状態に関係なく描ける（README 用の画像もこれで作る）。</summary>
    internal Bitmap RenderFrame()
    {
        var frame = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(frame);
        DrawRows(g, frame.Size);
        if (_previewEnabled)
        {
            var box = PreviewBox;
            if (box.Width > 0 && box.Height > 0)
            {
                EnsurePreviewLayer(box.Size);
                g.CompositingMode = CompositingMode.SourceCopy; // 不透明のまま貼る
                g.DrawImageUnscaled(_previewLayer!, box.Location);
            }
        }

        return frame;
    }

    /// <summary>バーのアニメーションを止めて、目標値に揃える。</summary>
    internal void SettleBars() => _bars.Step(double.MaxValue);

    private void DrawRows(Graphics g, Size size)
    {
        // 塗りは SourceCopy にする。半透明の上に半透明を重ねると、α値が足し合わされて濃くなるため
        g.CompositingMode = CompositingMode.SourceCopy;
        byte alpha = RowAlpha;
        g.Clear(Color.FromArgb(alpha, Background));
        int pad = Pad;
        int rowH = RowHeight;
        int barW = size.Width - pad * 2;
        int gap = Gap;

        using var track = new SolidBrush(Color.FromArgb(alpha, BarTrack));
        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var rect = new Rectangle(pad, pad + i * rowH, barW, rowH - gap);
            if (row.BarKey is string key)
            {
                g.FillRectangle(track, rect);
                double f = _bars.Get(key);
                float w = (float)(barW * f);
                if (w > 0.01f)
                {
                    using var bar = new SolidBrush(Color.FromArgb(alpha, row.GradientBar ? HeatColor(f) : row.BarColor));
                    g.FillRectangle(bar, rect.X, rect.Y, w, rect.Height);
                }
            }
        }

        // 文字は SourceOver で重ねる。GDI（TextRenderer）は α値を壊すので、GDI+ の DrawString を使う
        g.CompositingMode = CompositingMode.SourceOver;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
        };
        for (int i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var rect = new RectangleF(pad + gap * 2, pad + i * rowH, barW - gap * 2, rowH - gap);
            using var brush = new SolidBrush(row.TextColor);
            g.DrawString(row.Text, _font, brush, rect, sf);
        }
    }

    /// <summary>プレビュー枠を不透明なビットマップに描いてキャッシュする。画像・枚数・サイズが変わったときだけ描き直す。</summary>
    private void EnsurePreviewLayer(Size size)
    {
        if (!_previewDirty && _previewLayer is not null && _previewLayer.Size == size)
        {
            return;
        }

        _previewLayer?.Dispose();
        _previewLayer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        _previewDirty = false;

        using var g = Graphics.FromImage(_previewLayer);
        var box = new Rectangle(Point.Empty, size);
        g.Clear(BarTrack); // 余白も含めて不透明
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        if (_playlist.Current is not PreviewItem item)
        {
            using var dim = new SolidBrush(Dim);
            g.DrawString(_previewMessage, _font, dim, box, center);
            return;
        }

        var img = item.Image;
        var fit = Thumbnail.Fit(img.Size, size);
        var dest = new Rectangle((size.Width - fit.Width) / 2, (size.Height - fit.Height) / 2, fit.Width, fit.Height);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(img, dest);

        if (_playlist.Count > 1)
        {
            string label = $"{_playlist.Index + 1}/{_playlist.Count}";
            var ts = g.MeasureString(label, _font);
            var lr = new RectangleF(size.Width - ts.Width - 4, size.Height - ts.Height - 2, ts.Width + 2, ts.Height);
            using var shade = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
            using var text = new SolidBrush(Normal);
            g.FillRectangle(shade, lr);
            g.DrawString(label, _font, text, lr, center);
        }
    }

    // ---- 拡大縮小 ----

    /// <summary>Alt+ホイール 1 ノッチ（120）ごとに不透明度を 5% ずつ変える（上で濃く、下で薄く）。</summary>
    internal static double NextOpacity(double current, int wheelDelta) =>
        ClampOpacity(Math.Round(current + 0.05 * (wheelDelta / 120.0), 2));

    internal static double ClampOpacity(double o) =>
        double.IsFinite(o) ? Math.Clamp(o, MinOpacity, 1.0) : 0.85;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta == 0)
        {
            return;
        }

        if ((ModifierKeys & Keys.Alt) != 0)
        {
            double o = NextOpacity(_opacity, e.Delta);
            if (o != _opacity)
            {
                _opacity = o;
                Render(); // プレビュー枠はキャッシュ済みで不透明のまま。変わるのは行の部分だけ
                OpacityCommitted?.Invoke(this, _opacity);
            }

            return;
        }

        if ((ModifierKeys & Keys.Control) == 0)
        {
            return;
        }

        ApplyScale(NextScale(_scale, e.Delta), raiseEvent: true);
    }

    private void ApplyScale(double next, bool raiseEvent)
    {
        if (next == _scale)
        {
            return;
        }

        _scale = next;
        var old = _font;
        _font = MakeFont(_scale);
        old.Dispose();
        _previewDirty = true;
        ApplyLayout();
        KeepOnScreen();
        Render();
        if (raiseEvent)
        {
            ScaleCommitted?.Invoke(this, _scale);
        }
    }

    /// <summary>
    /// 拡大などで画面外にはみ出したら、画面の中へ押し戻す。
    /// 作業領域ではなく画面全体に収めるので、タスクバーの上に重ねて置ける（隠れないようにするのは <see cref="TopmostKeeper"/>）。
    /// </summary>
    private void KeepOnScreen()
    {
        var p = ClampIntoArea(Bounds, Screen.FromControl(this).Bounds);
        if (p != Location)
        {
            Location = p;
            LocationCommitted?.Invoke(this, Location);
        }
    }

    /// <summary>bounds が area に収まる左上の位置。area より大きい辺は area の左端・上端に揃える。</summary>
    internal static Point ClampIntoArea(Rectangle bounds, Rectangle area) => new(
        Math.Clamp(bounds.Left, area.Left, Math.Max(area.Left, area.Right - bounds.Width)),
        Math.Clamp(bounds.Top, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height)));

    // ---- 位置 ----

    private static Point InitialLocation(AppSettings s, Size size)
    {
        if (s.OverlayX is int x && s.OverlayY is int y)
        {
            var p = new Point(x, y);
            // モニター構成が変わって画面外になった場合は既定位置へ戻す（タスクバーの上も画面内として扱う）
            if (Screen.AllScreens.Any(sc => sc.Bounds.Contains(p)))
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

    // タスクバーも TopMost なので、タスクバーが前に出るとオーバーレイがその下に隠れる。ハンドルができたら見張りを始める
    private TopmostKeeper? _topmostKeeper;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _topmostKeeper ??= new TopmostKeeper(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _topmostKeeper?.Dispose();
            _slideTimer.Dispose();
            _animTimer.Dispose();
            _displayTimer.Dispose();
            _playlist.Dispose();
            _previewLayer?.Dispose();
            _font.Dispose();
        }

        base.Dispose(disposing);
    }
}
