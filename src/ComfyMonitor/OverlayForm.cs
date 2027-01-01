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
internal sealed partial class OverlayForm : Form
{
    private static readonly Color Normal = Color.Gainsboro;
    private static readonly Color Dim = Color.Gray;
    private static readonly Color Warn = Color.Orange;
    private static readonly Color Danger = Color.OrangeRed;
    private static readonly Color Background = Color.FromArgb(24, 24, 28);
    private static readonly Color BarTrack = Color.FromArgb(40, 40, 46);
    private static readonly Color MemoryWarning = Color.FromArgb(150, 90, 20);
    private OverlayTheme _theme;

    public void SetTheme(OverlayTheme theme)
    {
        if (_theme == theme) return;
        _theme = theme;
        RebuildClockRow(); // 時刻の書式と色はテーマで変わる
        ApplyScale(_scale, raiseEvent: false, refresh: true);
    }

    private const float BaseFontSize = 10f;
    // 既定の幅（文字数）。等幅フォントで幅を固定し、値の変化で窓が伸び縮みしないようにする。
    // 実際の幅は _widthChars（右端の枠のドラッグで変わる）。入らない文字は「…」で省略する
    private const int RowChars = OverlayWidth.DefaultChars;
    internal const double MinScale = 0.5; // 標準（1.0）の半分。タスクバーの高さに収まるように
    internal const double MaxScale = 3.0;
    internal const double MaxFocusScale = 9.0;

    /// <summary>
    /// 1 行分の表示内容。BarKey が null の行はバーを描かない。バーの長さは _bars が滑らかに追従させる。
    /// GradientBar が true の行は、BarColor を使わず、表示中の長さに応じて青→赤のグラデーション色で塗る。
    /// </summary>
    /// Big の行は Text を大きな文字（_bigFont）で左に、SubText を通常の文字で右に描く。高さは数字の実寸に合わせる（_bigRowHeight）。
    /// Analog の行は四角いアナログ時計と右側の 2 段年月日を描く。高さは通常行の AnalogClock.RowSpan 行分。
    private readonly record struct Row(string Text, Color TextColor, string? BarKey, Color BarColor, bool GradientBar = false,
        OverlayRows Kind = OverlayRows.None, bool Big = false, string? SubText = null, Color? SubColor = null,
        bool Analog = false, DateTime ClockTime = default);

    // 時刻の行。Windows の時刻を、秒が変わった直後に描き直す（ポーリングの間隔とは別に回す）
    private readonly System.Windows.Forms.Timer _clockTimer = new();
    private ClockStyle _clockStyle; // 通常・2 倍の文字・アナログ時計
    private bool _clockInCompact;   // 最小表示にも時刻の行を出す
    private DateTime? _clockAlarmAt; // 設定中の時刻アラーム（設定中はタイマー行の下にカウントダウンを出す）
    private Font _bigFont;
    private int _bigRowHeight;

    // 横幅（文字数）。右端の枠をドラッグして変える。ドラッグ中は _resizing で、窓の移動・クリックの数え・広げ戻しをしない
    private int _widthChars = OverlayWidth.DefaultChars;
    private bool _resizing;
    private int _resizeStartX;     // 押したときのカーソルの X（画面座標）
    private int _resizeStartChars; // 押したときの文字数
    private int _resizeShownChars; // 押したときに見えている幅の文字数
    private long _edgeLastMs = long.MinValue / 2; // 右端の枠を前に押した時刻（ダブルクリックで既定の幅に戻す）
    private Point _edgeLastPos;

    /// <summary>右端の枠のドラッグ・ダブルクリックで幅が決まった（文字数。0 は既定）。保存は受け取る側が行う。</summary>
    public event EventHandler<int>? WidthCommitted;

    // _built は全種類の行。そこから本体に出す行（_rows）と、最小表示中にマウスを乗せたとき足す行（_extraRows）を選ぶ
    private Row[] _built = [];
    private Row[] _rows = [];
    private Row[] _extraRows = []; // 選択項目のうち最小表示に無いもの（CPU・MEM は重ねて出さない）
    private OverlayRows _selected = OverlayRows.Text | OverlayRows.Preview; // 「表示する項目」のチェック
    private DisplayMode _mode;

    // 最小表示中のマウスオーバー。乗せてから _hoverDelayMs 経ったら、本体を広げて選択項目を足し、外れたら元に戻す。
    // 外れたことは MouseLeave に頼らず、カーソルの位置を見て判定する（ドラッグ中などに MouseLeave が来ないことがあるため）
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 50 };
    private readonly System.Diagnostics.Stopwatch _hoverClock = new();
    private readonly System.Windows.Forms.Timer _clockHoverTimer = new() { Interval = 50 };
    private readonly System.Diagnostics.Stopwatch _clockHoverElapsed = new();
    private readonly ToolTip _clockTip = new() { ShowAlways = true };
    private const int ClockHoverDelayMs = 700;
    private bool _clockTipVisible;
    private int _hoverDelayMs;
    private bool _hoverExpand;       // false なら、最小表示中にマウスを乗せても広げない
    private bool _expanded;          // マウスオーバーで広げている間 true
    private bool _expandUp;          // 上へ広げたか（タスクバーの上なら上）。上なら足す行とプレビューを上に置く
    private Rectangle _compactBounds; // 広げる前の位置と大きさ（戻すとき・広げた大きさが変わったときの基準）

    // ダブルクリック・トリプルクリックの判定用（1 回目の押下でドラッグに入るので、自前で判定する）。
    // ダブルクリックはトリプルクリックの途中でもあるので、ダブルクリックの時間だけ待って 3 回目が来なければ確定する
    private readonly ClickCounter _clicks = new();
    private readonly System.Windows.Forms.Timer _doubleClickTimer = new();
    private bool _firstClickWasClock;
    private bool _pendingClockDoubleClick;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    // バーの色。ETA（青緑）・GPU（青）・VRAM（紫）と見分けられる色にする
    private static readonly Color CpuBarColor = Color.FromArgb(160, 95, 25);  // 橙
    private static readonly Color MemBarColor = Color.FromArgb(150, 50, 110); // 桃
    private static readonly Color DiskBarColor = Color.FromArgb(45, 120, 60); // 緑（タスクマネージャーのディスクに合わせる）
    private static readonly Color NetBarColor = Color.FromArgb(130, 105, 30); // 黄土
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

    // サインイン直後の自動起動では、モニターや解像度がまだ揃っていないことがある。その間に画面内へ押し戻した位置を
    // 保存すると、タスクバーの上に置いていた位置が失われる。HoldSavedLocation の間は補正を保存せず、画面構成が
    // 落ち着いて保存位置が画面内に戻ったら、そこへ戻す。ユーザーが動かしたら（ドラッグ・表示モードの切り替えなど）やめる
    internal static readonly TimeSpan StartupHoldDuration = TimeSpan.FromMinutes(2);
    private Point? _heldLocation;
    private readonly System.Diagnostics.Stopwatch _holdClock = new();
    private readonly PreviewPlaylist<PreviewItem> _playlist = new();
    private Func<ImageRef, Task<bool?>>? _imageExists;
    private bool _checkingSlide;
    private bool _previewEnabled;
    private string _previewMessage = "No image";

    // プレビュー枠の描画結果のキャッシュ。バーのアニメーション中に、毎フレーム画像を縮小描画しないようにする
    private Bitmap? _previewLayer;
    private bool _previewDirty = true;

    public event EventHandler<Point>? LocationCommitted;
    public event EventHandler<double>? ScaleCommitted;
    public event EventHandler<double>? OpacityCommitted;

    /// <summary>オーバーレイをダブルクリックした（表示モードの切り替え。保存は受け取る側が行う）。</summary>
    public event EventHandler? DisplayModeToggleRequested;

    /// <summary>時刻の行をダブルクリックした。時刻アラームの設定を開く。</summary>
    public event EventHandler? ClockAlarmRequested;

    /// <summary>オーバーレイをトリプルクリックした（メモ欄の出し入れ）。</summary>
    public event EventHandler? MemoToggleRequested;

    /// <summary>
    /// オーバーレイに付いて出る窓（メモ欄）。最小表示で広げている間、カーソルがこの窓の上にあっても広げたままにする
    /// （広げた窓に合わせてメモ欄も動くので、メモ欄へ移ったとたんに縮むと、メモ欄がカーソルの下から逃げる）。
    /// </summary>
    private Form? _hoverCompanion;

    // メモ欄のボタン（Issue #15）。メモ欄を出している間だけ、メモ欄に接する行（上に出していれば一番上、下なら一番下）の
    // 右端に並べる。文字にかかるときはボタン用の行を足す（_memoOwnRow。メモ欄を閉じるまで外さない＝文字の長さが少し
    // 変わるたびに窓の高さが伸び縮みしないように）。メモ欄が上なら足した分だけ上へ伸ばし、下端の位置を保つ
    private IReadOnlyList<MemoButton>? _memoButtons;
    private bool _memoAbove;
    private bool _memoOwnRow;
    private bool _memoRowApplied; // 今の大きさにボタン用の行を含めているか
    private int _hotButton = -1;
    private readonly ToolTip _buttonTip = new();
    private Font? _iconFont;
    private static readonly Color ButtonBack = Color.FromArgb(48, 48, 56);
    private static readonly Color ButtonHot = Color.FromArgb(78, 78, 92);

    public void SetHoverCompanion(Form? companion) => _hoverCompanion = companion;

    public OverlayForm(AppSettings settings, ContextMenuStrip menu)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        ContextMenuStrip = menu;

        _opacity = ClampOpacity(settings.OverlayOpacity);
        _theme = settings.GetTheme();
        _scale = ClampScale(settings.OverlayScale, OverlayMode.Parse(settings.DisplayMode) == DisplayMode.TimerOnly);
        _tempBarMinC = settings.TempBarMinC;
        _tempBarMaxC = settings.TempBarMaxC;
        _font = MakeFont(_scale);
        _bigFont = MakeFont(_scale, BigFontRatio);
        UpdateBigRowHeight();
        _widthChars = OverlayWidth.Effective(settings.OverlayWidthChars);
        _clockStyle = settings.GetClockStyle();
        _clockInCompact = settings.ClockInCompact;
        _clockAlarmAt = settings.ClockAlarmAt;
        _clockTimer.Tick += (_, _) => TickClock();
        _previewEnabled = settings.PreviewEnabled;
        _mode = OverlayMode.Parse(settings.DisplayMode);
        _hoverDelayMs = settings.HoverDelayMs;
        _hoverExpand = settings.HoverExpand;
        InitTimer(settings);
        _hoverTimer.Tick += (_, _) => TrackHover();
        _clockHoverTimer.Tick += (_, _) => TrackClockHover(PointToClient(Cursor.Position));
        _slideTimer.Interval = (int)Math.Round(settings.PreviewIntervalSec * 1000);
        _playlist.StopAtLast = settings.PreviewStopAtLast;
        _slideTimer.Tick += async (_, _) => await AdvanceSlideAsync();
        _bars.TimeConstantMs = BarAnimator.TimeConstantFor(settings.PollIntervalMs);
        _animTimer.Tick += (_, _) => AnimateBars();
        _displayTimer.Tick += (_, _) => OnDisplayChanged();
        _doubleClickTimer.Tick += (_, _) => ConfirmDoubleClick();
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
        // メモ欄のボタンを押したときは、オーバーレイを前面化しない（メモ欄の入力を続けられるように）
        const int WM_MOUSEACTIVATE = 0x0021;
        const int MA_NOACTIVATE = 3;
        if (m.Msg == WM_MOUSEACTIVATE && _memoButtons is not null && HitMemoButton(PointToClient(Cursor.Position)) >= 0)
        {
            m.Result = MA_NOACTIVATE;
            return;
        }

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
    /// <param name="io">ディスクと通信量。Disks は表示するディスクだけに絞ってから渡す。</param>
    /// <param name="remindIn">冷却完了の再通知を待っている間の残り時間。待っていなければ null。</param>
    /// <param name="visible">「表示する項目」のチェック。実際に出す行は表示モードで決まる（<see cref="OverlayMode.MainRows"/>）。</param>
    public void UpdateView(int? queue, LastRunInfo? last, EtaInfo? eta, GpuSnapshot? gpu, int tempWarnC, int? coolThresholdC,
        bool coolWaiting, DateTimeOffset now, SystemSnapshot sys, OverlayRows visible, IoSnapshot? io = null,
        TimeSpan? remindIn = null)
    {
        // 行はモードやチェックに関係なく全種類を作り、出す行は RefreshRowSets で選ぶ
        // （モードを切り替えたとき、次のポーリングを待たずに出し直せるように）
        _selected = visible;
        const OverlayRows build = OverlayRows.Text;
        var rows = new List<Row>(8);
        void Add(OverlayRows kind, Row row) => rows.Add(row with { Kind = kind });

        // 時刻は一番上に置く（ほかの行の値が変わっても、時刻の位置が動かないように）
        var clockNow = DateTime.Now;
        Add(OverlayRows.Clock, ClockRow(clockNow));
        Add(OverlayRows.Timer, TimerRow()); // 時刻のすぐ下
        Add(OverlayRows.ClockAlarm, ClockAlarmRow(clockNow)); // タイマーのすぐ下

        if (build.HasFlag(OverlayRows.Queue))
        {
            Add(OverlayRows.Queue, queue is int q
                ? new Row($"ComfyUI  Queue: {q}", q > 0 ? Color.LightSkyBlue : Normal, null, default)
                : new Row("ComfyUI: Offline", Dim, null, default));
        }

        if (build.HasFlag(OverlayRows.Last))
        {
            Add(OverlayRows.Last, new Row($"Last : {Format.LastRun(last)}", last?.Status == "error" ? Danger : Normal, null, default));
        }

        // バーの目標値は、行を出さないときも更新する（表示に戻したとき、古い長さから伸び縮みしないように）
        // ETA の行のバーは、実行中の 1 件の推定進み具合。キューが空なら 0 に戻す
        _bars.SetTarget("eta", eta?.CurrentProgress ?? 0);
        if (build.HasFlag(OverlayRows.Eta))
        {
            if (eta is not null)
            {
                Add(OverlayRows.Eta, new Row($"ETA  : {Format.Eta(eta)}", Color.LightSkyBlue, "eta", Color.FromArgb(25, 95, 120)));
            }
            else if (queue == 0 && last?.EndedAt is DateTimeOffset ended)
            {
                // キューが空なら、最後のプロンプトが終わってからの経過時間を出す（GPU を休ませた時間の目安）
                Add(OverlayRows.Eta, new Row($"ETA  : {Format.SinceFinished(ended, now)}", Normal, null, default));
            }
            else
            {
                Add(OverlayRows.Eta, new Row("ETA  : --", Dim, null, default));
            }
        }

        // CPU とメモリは GPU の行の上に出す
        _bars.SetTarget("cpu", (sys.CpuPercent ?? 0) / 100.0);
        if (build.HasFlag(OverlayRows.Cpu))
        {
            // クロックは使用率の後ろに出す（例：「CPU  :  12%  4.6 GHz」）。取れなければ使用率だけ
            string clock = sys.CpuGhz is double ghz ? $"  {ghz:0.0} GHz" : "";
            Add(OverlayRows.Cpu, sys.CpuPercent is double cpu
                ? new Row($"CPU  : {cpu,3:0}%{clock}", Normal, "cpu", CpuBarColor)
                : new Row("CPU  : --", Dim, null, default));
        }

        _bars.SetTarget("mem", sys.MemPercent / 100.0);
        if (build.HasFlag(OverlayRows.Mem))
        {
            Add(OverlayRows.Mem, sys.MemTotal > 0
                ? new Row(
                    $"MEM  : {Format.Gb(sys.MemUsed)} / {Format.Gb(sys.MemTotal)} GB ({sys.MemPercent:0}%)",
                    sys.MemPercent >= 90 ? Warn : Normal,
                    "mem",
                    sys.MemPercent >= 90 ? MemoryWarning : MemBarColor)
                : new Row("MEM  : N/A", Dim, null, default));
        }

        if (gpu is GpuSnapshot g)
        {
            _bars.SetTarget("gpu", g.UtilPercent / 100.0);
            _bars.SetTarget("vram", g.MemPercent / 100.0);
            _bars.SetTarget("temp", TempFraction(g.TempC, _tempBarMinC, _tempBarMaxC));
        }

        if (build.HasFlag(OverlayRows.Gpu))
        {
            Add(OverlayRows.Gpu, gpu is GpuSnapshot gu
                ? new Row($"GPU  : {gu.UtilPercent,3}%", Normal, "gpu", Color.FromArgb(30, 90, 160))
                : new Row("GPU  : N/A", Dim, null, default));
        }

        if (build.HasFlag(OverlayRows.Vram))
        {
            Add(OverlayRows.Vram, gpu is GpuSnapshot gv
                ? new Row(
                    $"VRAM : {Format.Gb(gv.MemUsed)} / {Format.Gb(gv.MemTotal)} GB ({gv.MemPercent:0}%)",
                    gv.MemPercent >= 95 ? Warn : Normal,
                    "vram",
                    gv.MemPercent >= 95 ? MemoryWarning : Color.FromArgb(90, 60, 150))
                : new Row("VRAM : N/A", Dim, null, default));
        }

        if (build.HasFlag(OverlayRows.Temp))
        {
            if (gpu is GpuSnapshot gt)
            {
                Color tc = TempColor(gt.TempC, tempWarnC);
                string cooling = CoolingLabel(coolThresholdC, coolWaiting, remindIn);
                Add(OverlayRows.Temp, new Row($"Temp : {gt.TempC,3}°C{cooling}", tc, "temp", default, GradientBar: true));
            }
            else
            {
                Add(OverlayRows.Temp, new Row("Temp : N/A", Dim, null, default));
            }
        }

        // ディスクと通信量は最後に置く（行が増えても、上の行の位置が変わらないように）
        foreach (var d in io?.Disks ?? [])
        {
            string key = "disk:" + d.Key;
            _bars.SetTarget(key, d.ActivePercent / 100.0);
            string label = d.Label.Length > 6 ? d.Label[..6] : d.Label;
            Add(OverlayRows.Disk, new Row(
                $"{label,-6}{d.ActivePercent,3:0}%  R {Format.Rate(d.ReadBps),5} W {Format.Rate(d.WriteBps),5}",
                Normal, key, DiskBarColor));
        }

        if (io?.Net is NetSample n)
        {
            _bars.SetTarget("net", n.Fraction);
            Add(OverlayRows.Net, new Row($"NET  : ↓{Format.Rate(n.RxBps),5}  ↑{Format.Rate(n.TxBps),5}", Normal, "net", NetBarColor));
        }
        else
        {
            _bars.SetTarget("net", 0);
            Add(OverlayRows.Net, new Row("NET  : --", Dim, null, default));
        }

        _built = [.. rows];
        string diagSig = string.Join(",", rows.Select(r => r.BarKey ?? r.Kind.ToString()));
        if (diagSig != _diagRows)
        {
            AppLog.Write($"diag rows: {rows.Count} [{diagSig}]");
            _diagRows = diagSig;
        }

        RefreshRowSets();
        ApplyLayout();
        if (_bars.IsAnimating && !_animTimer.Enabled)
        {
            _animClock.Restart();
            _animTimer.Start();
        }

        UpdateClockTimer();
        Render();
    }

    // ---- 時刻 ----

    internal static string PacificStandardTimeText(DateTimeOffset now) =>
        now.ToOffset(TimeSpan.FromHours(-8)).ToString("'PST' yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 時刻の日付と時分秒。書式はテーマに合わせる（標準 2026/12/20、SF は ISO 8601 風の 2026-12-20、
    /// サイバーパンクは 2026.12.20）。区切りがロケールで変わらないよう InvariantCulture で書く。
    /// </summary>
    internal static (string Date, string Time) ClockParts(OverlayTheme theme, DateTime t)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        string date = theme switch
        {
            OverlayTheme.SciFi => t.ToString("yyyy-MM-dd", ci),
            OverlayTheme.Cyberpunk => t.ToString("yyyy.MM.dd", ci),
            _ => t.ToString("yyyy/MM/dd", ci),
        };
        return (date, t.ToString("HH:mm:ss", ci));
    }

    /// <summary>通常の高さの時刻の行の文字（RowChars の 30 文字に収める）。</summary>
    internal static string ClockText(OverlayTheme theme, DateTime t)
    {
        var (date, time) = ClockParts(theme, t);
        return theme switch
        {
            OverlayTheme.SciFi => $"TIME : {date}T{time}",
            OverlayTheme.Cyberpunk => $"TIME : {date} // {time}",
            _ => $"Time : {date} {time}",
        };
    }

    /// <summary>時刻の文字の色。標準はほかの行と同じ、SF は水色、サイバーパンクはネオンの桃色。</summary>
    internal static Color ClockColor(OverlayTheme theme) => theme switch
    {
        OverlayTheme.SciFi => Color.FromArgb(110, 230, 255),
        OverlayTheme.Cyberpunk => Color.FromArgb(255, 70, 200),
        _ => Normal,
    };

    /// <summary>日付だけ別の色にするテーマの色。サイバーパンクは右下の角飾りの青いネオン（Color.Cyan）に合わせる。ほかは null（時刻と同じ色）。</summary>
    internal static Color? ClockDateColor(OverlayTheme theme) => theme == OverlayTheme.Cyberpunk ? Color.Cyan : null;

    /// <summary>時刻アラームのカウントダウン文字（RowChars の 30 文字に収める）。</summary>
    internal static string ClockAlarmText(OverlayTheme theme, TimeSpan remaining, DateTime target)
    {
        string left = Format.AlarmCountdown(remaining);
        string at = target.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return theme switch
        {
            OverlayTheme.SciFi => $"ALARM: {left} [{at}]",
            OverlayTheme.Cyberpunk => $"ALARM: {left} // {at}",
            _ => $"Alarm: {left} ({at})",
        };
    }

    /// <summary>時刻アラームの文字の色。残り 3 秒以下はタイマーと同じ赤、それ以外はテーマの時刻色。</summary>
    internal static Color ClockAlarmColor(OverlayTheme theme, TimeSpan remaining) =>
        remaining <= CountdownTimer.CriticalRemaining ? Color.FromArgb(255, 80, 70) : ClockColor(theme);

    /// <summary>時刻アラームの設定時刻だけ別の色にするテーマの色。残り 3 秒以下は全体を赤にする。</summary>
    internal static Color? ClockAlarmTargetColor(OverlayTheme theme, TimeSpan remaining) =>
        remaining <= CountdownTimer.CriticalRemaining ? null : ClockDateColor(theme);

    private Row ClockAlarmRow(DateTime now)
    {
        if (_clockAlarmAt is not DateTime target || ClockAlarmSchedule.Remaining(target, now) is not TimeSpan remaining)
        {
            return new Row("", Normal, null, default, Kind: OverlayRows.ClockAlarm);
        }

        Color? subColor = ClockAlarmTargetColor(_theme, remaining);
        string? subText = subColor is null ? null : target.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return new Row(ClockAlarmText(_theme, remaining, target), ClockAlarmColor(_theme, remaining), null, default,
            Kind: OverlayRows.ClockAlarm, SubText: subText, SubColor: subColor);
    }

    /// <summary>時刻アラームの設定時刻を反映する。行の出し入れは画面の下端・上端をそろえる。</summary>
    public void SetClockAlarm(DateTime? target)
    {
        if (_clockAlarmAt == target)
        {
            return;
        }

        bool visibilityChanged = (_clockAlarmAt is not null) != (target is not null);
        if (visibilityChanged)
        {
            ResizeAnchored(() =>
            {
                _clockAlarmAt = target;
                RebuildClockRow();
            });
            return;
        }

        _clockAlarmAt = target;
        RebuildClockRow();
        UpdateClockTimer();
        Render();
    }

    private Row ClockRow(DateTime t)
    {
        if (_clockStyle == ClockStyle.Analog)
        {
            return new Row("", ClockColor(_theme), null, default, Kind: OverlayRows.Clock, Analog: true, ClockTime: t);
        }

        if (_clockStyle == ClockStyle.Normal)
        {
            // 通常の行では、SubText（日付）の部分だけを SubColor で塗る
            return new Row(ClockText(_theme, t), ClockColor(_theme), null, default, Kind: OverlayRows.Clock,
                SubText: ClockDateColor(_theme) is null ? null : ClockParts(_theme, t).Date, SubColor: ClockDateColor(_theme));
        }

        var (date, time) = ClockParts(_theme, t);
        return new Row(time, ClockColor(_theme), null, default, Kind: OverlayRows.Clock, Big: true, SubText: date,
            SubColor: ClockDateColor(_theme));
    }

    /// <summary>時刻または時刻アラームの行を出す可能性があるか（最小表示で広げたときに足す行も含める）。</summary>
    private bool ClockWanted => _clockAlarmAt is not null
        || (_mode != DisplayMode.TimerOnly &&
            (OverlayRowSet.Effective(_selected) | OverlayMode.MainRows(_mode, _selected, _clockInCompact)).HasFlag(OverlayRows.Clock));

    private void UpdateClockTimer()
    {
        if (!Visible || !ClockWanted)
        {
            _clockTimer.Stop();
            return;
        }

        if (!_clockTimer.Enabled)
        {
            ScheduleClockTick();
            _clockTimer.Start();
        }
    }

    // 秒が変わった直後に起きるよう、毎回次の秒の頭までの時間を設定し直す
    private void ScheduleClockTick() => _clockTimer.Interval = Math.Max(20, 1000 - DateTime.Now.Millisecond + 15);

    private void TickClock()
    {
        ScheduleClockTick();
        RebuildClockRow();
        Render();
        UpdateClockTimer();
    }

    /// <summary>_built の時刻・時刻アラームの行を作り直す（行の高さは変えない前提。変わるときは呼び出し側で ApplyLayout する）。</summary>
    private void RebuildClockRow()
    {
        var now = DateTime.Now;
        bool changed = false;
        int i = Array.FindIndex(_built, r => r.Kind == OverlayRows.Clock);
        if (i >= 0)
        {
            _built[i] = ClockRow(now);
            changed = true;
        }

        int j = Array.FindIndex(_built, r => r.Kind == OverlayRows.ClockAlarm);
        if (j >= 0)
        {
            _built[j] = ClockAlarmRow(now);
            changed = true;
        }

        if (changed)
        {
            RefreshRowSets();
        }
    }

    /// <summary>時刻の表示形式（通常・2 倍の文字・アナログ）。行の高さが変わるので、窓の大きさを直す。</summary>
    public void SetClockStyle(ClockStyle style)
    {
        if (_clockStyle == style) return;
        ResizeAnchored(() =>
        {
            _clockStyle = style;
            RebuildClockRow();
        });
    }

    /// <summary>最小表示にも時刻を出すか。</summary>
    public void SetClockInCompact(bool include)
    {
        if (_clockInCompact == include) return;
        ResizeAnchored(() => _clockInCompact = include);
    }

    /// <summary>
    /// 行の高さが変わる切り替え。表示モードの切り替えと同じく、画面の下半分なら下端をそろえる
    /// （タスクバーの上に置いた窓が下へはみ出さないように）。
    /// </summary>
    private void ResizeAnchored(Action change)
    {
        Collapse();
        var before = Bounds;
        var screen = Screen.FromRectangle(before).Bounds;
        change();
        RefreshRowSets();
        ApplyLayout();
        var p = OverlayMode.AnchorResize(before, Size, screen);
        if (p != Location)
        {
            Location = p;
            CommitLocation();
        }

        UpdateClockTimer();
        Render();
    }

    /// <summary>更新間隔が変わったら、バーの追従速度も合わせる。</summary>
    public void SetPollInterval(int pollIntervalMs) => _bars.TimeConstantMs = BarAnimator.TimeConstantFor(pollIntervalMs);

    /// <summary>プレビュー画像の切り替え間隔を変える。</summary>
    public void SetSlideInterval(double seconds) => _slideTimer.Interval = Math.Max(100, (int)Math.Round(seconds * 1000));

    /// <summary>
    /// 一巡したら最後の画像で止めるか。止めていても切り替えのタイマーは回し続け、最後の画像の存在確認を行う。
    /// 止めた状態で外すと、次の切り替えから先頭へ戻って回り始める。
    /// </summary>
    public void SetSlideStopAtLast(bool stop) => _playlist.StopAtLast = stop;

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

    public void SetScale(double scale) => ApplyScale(ClampScale(scale, _mode == DisplayMode.TimerOnly), raiseEvent: false);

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
            SetPreviewImages([], "No image", null);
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
                _previewMessage = "Image deleted";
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

    /// <summary>
    /// Temp の行の後ろに付ける冷却の表示。通知する温度は常に出す（設定を変えたことが画面で分かるように）。
    /// 冷却を待っている間は「冷却待ち」、冷却完了の再通知を待っている間は温度の代わりに残り時間を出す。
    /// </summary>
    internal static string CoolingLabel(int? thresholdC, bool waiting, TimeSpan? remindIn) =>
        thresholdC is not int c ? ""
        : waiting ? $"  Cooling <{c}°C"
        : remindIn is TimeSpan r ? $"  Alert in {Format.RemindIn(r)}"
        : $"  Alert <{c}°C";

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
    internal static double NextScale(double current, int wheelDelta, bool focus = false)
    {
        double steps = wheelDelta / 120.0;
        return ClampScale(Math.Round(current * Math.Pow(1.1, steps), 2), focus);
    }

    internal static double ClampScale(double s, bool focus = false) =>
        double.IsFinite(s) ? Math.Clamp(s, MinScale, focus ? MaxFocusScale : MaxScale) : 1.0;

    // ---- 描画とレイアウト ----

    // 大きな文字の行の文字の倍率。時分秒（8 文字）と日付（10 文字）が行の幅（RowChars）に収まる大きさにする
    private const float BigFontRatio = 2f;

    private Font MakeFont(double scale, float ratio = 1f) => new("Consolas", (float)(BaseFontSize * scale * ratio),
        _theme == OverlayTheme.Classic ? FontStyle.Regular : FontStyle.Bold);

    /// <summary>行の高さの合計（ピクセル）。</summary>
    private int RowsHeight(Row[] rows) => rows.Sum(HeightOf);

    /// <summary>i 番目の行の上端（行の領域の先頭からの距離）。</summary>
    private int RowTop(Row[] rows, int i) => rows.Take(i).Sum(HeightOf);

    private int HeightOf(Row row) => row.Analog ? RowHeight * AnalogClock.RowSpan
        : row.Big ? _bigRowHeight
        : RowHeight;

    /// <summary>
    /// 大きな文字の行の高さ。フォントの行の高さではなく、数字と「:」の字形の実寸に余白（上下に Gap ずつ＋行の間の Gap）を
    /// 足しただけにする（フォントの行の高さには数字の上に使わない余白があり、そのままだと上が空く）。
    /// </summary>
    private void UpdateBigRowHeight()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        _bigRowHeight = (int)Math.Ceiling(GlyphBounds(g, "0123456789:", _bigFont).Height) + Gap * 3;
    }

    internal static int ThemePadding(double scale) => (int)Math.Round(14 * scale);
    private int Pad => _theme == OverlayTheme.Classic ? (int)Math.Round(6 * _scale) : ThemePadding(_scale);

    private int Gap => Math.Max(1, (int)Math.Round(2 * _scale));

    private int RowHeight => _font.Height + (int)Math.Round(4 * _scale);

    /// <summary>本体にプレビューを出すか。最小表示のときは出さない（マウスを乗せて広げたときは出す）。</summary>
    private bool MainPreview => _previewEnabled && _mode == DisplayMode.Selected;

    /// <summary>広げると何か増えるか。選択項目が CPU・MEM だけ（プレビューも無し）なら広げない。</summary>
    private bool CanExpand => _extraRows.Length > 0 || _previewEnabled;

    /// <summary>
    /// 今描く行。上へ広げたときは、足す行を上に、最小表示の行（CPU・MEM）を下に置く。
    /// 最小表示の行が元の位置から動かないので、乗せているマウスの下の表示が変わらない。
    /// </summary>
    private Row[] BaseRows => !_expanded ? _rows : _expandUp ? ExpandedUpRows() : [.. _rows, .. _extraRows];

    // タイマーや時刻アラームの行があるときは、時刻・タイマー・アラームを一番上に保ち、足す行は CPU・MEM との間に入れる
    private Row[] ExpandedUpRows()
    {
        int head = Array.FindIndex(_rows, r => r.Kind == OverlayRows.ClockAlarm);
        if (head < 0)
        {
            head = Array.FindIndex(_rows, r => r.Kind == OverlayRows.Timer);
        }

        head++;
        return [.. _rows[..head], .. _extraRows, .. _rows[head..]];
    }

    /// <summary>今描く行。メモ欄のボタン用の行を足すときは、メモ欄の側（上か下）に空の行を足す。</summary>
    private Row[] CurrentRows
    {
        get
        {
            var rows = BaseRows;
            if (!MemoRowShown)
            {
                return rows;
            }

            var blank = new Row("", Normal, null, default);
            return _memoAbove ? [blank, .. rows] : [.. rows, blank];
        }
    }

    private bool MemoRowShown => _memoButtons is not null && _memoOwnRow;

    private bool CurrentPreview => _expanded ? _previewEnabled : MainPreview;

    private bool PreviewOnTop => _expanded && _expandUp;

    private Rectangle PreviewBox(int rowsHeight, Size size, bool onTop)
    {
        int side = size.Width - Pad * 2;
        if (onTop)
        {
            return new Rectangle(Pad, Pad, side, side);
        }

        int top = Pad + rowsHeight - Gap + Pad;
        return new Rectangle(Pad, top, side, size.Height - top - Pad);
    }

    private Size SizeFor(int rowsHeight, bool preview)
    {
        int textWidth = TextRenderer.MeasureText(new string('0', _widthChars), _font).Width;
        int height = rowsHeight + Pad * 2 - (int)Math.Round(2 * _scale);
        if (preview)
        {
            height += textWidth + Pad; // 行と同じ幅の正方形の枠
        }

        return new Size(textWidth + Pad * 2, height);
    }

    /// <summary>_built から、本体の行と、広げたとき足す行を選び直す。</summary>
    private void RefreshRowSets()
    {
        var main = OverlayMode.MainRows(_mode, _selected, _clockInCompact, _timerShown, _clockAlarmAt is not null);
        var extra = OverlayRowSet.Effective(_selected) & ~OverlayMode.CompactRowsFor(_clockInCompact);
        _rows = [.. _built.Where(r => main.HasFlag(r.Kind))];
        _extraRows = _mode == DisplayMode.Compact ? [.. _built.Where(r => extra.HasFlag(r.Kind))] : [];
    }

    private void ApplyLayout()
    {
        if (_expanded && !CanExpand)
        {
            Collapse(); // 広げている間に、足す項目のチェックが全部外れた
            return;
        }

        DecideMemoRow();
        bool rowChanged = MemoRowShown != _memoRowApplied;
        int before = ClientSize.Height;
        var size = SizeFor(RowsHeight(CurrentRows), CurrentPreview);
        if (ClientSize != size)
        {
            ClientSize = size;
            _previewDirty = true;
        }

        if (rowChanged)
        {
            _memoRowApplied = MemoRowShown;
            int dh = size.Height - before;
            if (_expanded)
            {
                // 広げる前の位置と大きさにも足しておく（元に戻したとき、ボタンの行の分だけずれないように）
                _compactBounds = _memoAbove
                    ? new Rectangle(_compactBounds.Left, _compactBounds.Top - dh, _compactBounds.Width, _compactBounds.Height + dh)
                    : new Rectangle(_compactBounds.Left, _compactBounds.Top, _compactBounds.Width, _compactBounds.Height + dh);
            }
            else if (_memoAbove && dh != 0)
            {
                Location = new Point(Left, Top - dh); // 上に足した行の分だけ上へ伸ばす（下端を動かさない）
                if (!MemoRowShown)
                {
                    CommitLocation(); // 行を外して元の位置に戻ったので、保存し直す
                }
            }
        }

        if (_expanded)
        {
            // 広げている間に行の数が変わっても、最小表示の部分を元の位置に保つ（位置は保存しない）
            var (top, up) = OverlayMode.Expand(_compactBounds, size.Height, Screen.FromPoint(_compactBounds.Location).Bounds);
            _expandUp = up;
            Location = new Point(_compactBounds.Left, top);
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
        else
        {
            Collapse();
        }

        if (!Visible)
        {
            StopClockHover();
            CancelTimerPress();
        }

        RefreshAlert(); // 隠している間は視覚通知の期限だけを追う
        UpdateClockTimer(); // 隠している間は時刻を描き直さない
        RebuildClockRow();
        Render(); // 非表示の間は描画していないので、表示した時に最新の状態を描く
    }

    private void OnDisplayChanged()
    {
        _displayTimer.Stop();
        var before = Location;
        if (IsHoldingLocation && !_expanded
            && HeldLocationToRestore(_heldLocation, Location, Screen.AllScreens.Select(sc => sc.Bounds)) is Point back)
        {
            Location = back; // 起動直後に寄せていた窓を、モニターが揃ったので保存位置へ戻す
        }

        KeepOnScreen();
        AppLog.Write(before == Location
            ? $"overlay: 画面構成か DPI が変わった（位置 {Location.X},{Location.Y} のまま）"
            : $"overlay: 画面構成か DPI が変わったので画面内へ移した（{before.X},{before.Y} -> {Location.X},{Location.Y}）");
        Render();
    }

    // DPI の違うモニターへ移ると、WinForms が Windows の提案する大きさへウィンドウを変える。
    // レイヤードウィンドウの大きさは自前のレイアウトで決めるので、元に戻してから画面内に収める
    // 位置の補正はここでは行わず、少し待ってから行う（移動するとまた DPI が変わり、通知が入れ子になるため）
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyLayout();
        Render();
        _displayTimer.Stop();
        _displayTimer.Start();
    }

    /// <summary>全体を 32bit ARGB のビットマップに描き、UpdateLayeredWindow で画面に出す。</summary>
    private string _diagRows = "";
    private string _diagFrame = "";

    private void Render()
    {
        if (!IsHandleCreated || !Visible || IsDisposed || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        using var frame = RenderFrame();
        string diagFrame = $"rows={CurrentRows.Length} expanded={_expanded} client={ClientSize.Width}x{ClientSize.Height} " +
            $"need={SizeFor(RowsHeight(CurrentRows), CurrentPreview).Height} at={Left},{Top}";
        if (diagFrame != _diagFrame)
        {
            AppLog.Write($"diag frame: {diagFrame}");
            _diagFrame = diagFrame;
        }

        LayeredWindow.Update(this, frame);
    }

    /// <summary>画面に出す 1 フレームを 32bit ARGB で描く。表示状態に関係なく描ける（README 用の画像もこれで作る）。</summary>
    internal Bitmap RenderFrame() => RenderFrame(CurrentRows, CurrentPreview, PreviewOnTop, ClientSize);

    private Bitmap RenderFrame(Row[] rows, bool preview, bool previewOnTop, Size size)
    {
        var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(frame);
        var box = PreviewBox(RowsHeight(rows), size, previewOnTop);
        DrawRows(g, frame.Size, rows, preview && previewOnTop ? box.Bottom : 0);
        DrawMemoButtons(g, rows, preview, previewOnTop, size);
        if (preview)
        {
            if (box.Width > 0 && box.Height > 0)
            {
                EnsurePreviewLayer(box.Size);
                g.CompositingMode = CompositingMode.SourceCopy; // 不透明のまま貼る
                g.DrawImageUnscaled(_previewLayer!, box.Location);
            }
        }

        DrawResizeGrip(g, size);

        return frame;
    }

    /// <summary>バーのアニメーションを止めて、目標値に揃える。</summary>
    internal void SettleBars() => _bars.Step(double.MaxValue);

    /// <param name="offsetY">行を描き始める位置のずれ（プレビューを上に置いたとき、その下から描く）。</param>
    private void DrawRows(Graphics g, Size size, Row[] rows, int offsetY)
    {
        // 塗りは SourceCopy にする。半透明の上に半透明を重ねると、α値が足し合わされて濃くなるため
        g.CompositingMode = CompositingMode.SourceCopy;
        byte alpha = RowAlpha;
        bool cyber = _theme == OverlayTheme.Cyberpunk;
        bool styled = _theme != OverlayTheme.Classic;
        Color background = ThemeBackground(_theme);
        g.Clear(styled ? Color.Transparent : Color.FromArgb(alpha, background));
        int pad = Pad;
        int rowH = RowHeight;
        int barW = size.Width - pad * 2;
        int gap = Gap;

        if (styled) DrawFrame(g, size, alpha, cyber, pad);
        using var track = new SolidBrush(Color.FromArgb(alpha, BarTrack));
        int y = offsetY + pad;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var rect = new Rectangle(pad, y, barW, HeightOf(row) - gap);
            y += HeightOf(row);
            if (row.Kind == OverlayRows.Timer)
            {
                DrawTimerBar(g, rect, row, alpha, styled, cyber, track);
                continue;
            }

            if (row.BarKey is string key)
            {
                double f = _bars.Get(key);
                if (styled)
                {
                    DrawThemeBar(g, rect, row, f, alpha, cyber);
                    continue;
                }
                g.FillRectangle(track, rect);
                float w = (float)(barW * f);
                if (w > 0.01f)
                {
                    using var bar = new SolidBrush(Color.FromArgb(alpha, row.GradientBar ? HeatColor(f) : row.BarColor));
                    g.FillRectangle(bar, rect.X, rect.Y, w, rect.Height);
                }
            }
        }

        DrawAlertTint(g, size, styled, pad); // 背景とバーの上、文字の下に重ねる（文字は読めるまま）

        // 文字は SourceOver で重ねる。GDI（TextRenderer）は α値を壊すので、GDI+ の DrawString を使う
        g.CompositingMode = CompositingMode.SourceOver;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
            Trimming = StringTrimming.EllipsisCharacter, // 幅を狭めて入らない文字は「…」で省略する
        };
        y = offsetY + pad;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            int rowTop = y;
            int h = HeightOf(row);
            var rect = new RectangleF(pad + gap * 2, rowTop, barW - gap * 2, h - gap);
            y += h;
            if (row.Analog)
            {
                DrawAnalogClockRow(g, row, new RectangleF(pad, rowTop, barW, h - gap), alpha);
                continue;
            }
            if (row.Kind == OverlayRows.Timer)
            {
                DrawTimerRow(g, row, new Rectangle(pad, (int)rect.Top, barW, (int)rect.Height));
                continue;
            }

            Color ink = row.TextColor;
            if (styled && (ink == Normal || ink == Color.LightSkyBlue))
                ink = row.GradientBar ? Color.Gold : Color.White;
            using var brush = new SolidBrush(ink);
            if (!row.Big)
            {
                if (!DrawTinted(g, row, brush, rect, sf))
                {
                    g.DrawString(row.Text, _font, brush, rect, sf);
                }

                continue;
            }

            // 大きな文字の行：大きな文字を左に、補足（時刻の日付）を右に通常の文字で。
            // フォントの行の高さには字形の上の余白（アクセント記号の分）が含まれ、数字は下寄りに描かれる。
            // 行の高さで中央にそろえると上が空いて見えるので、実際の字形の範囲で上下中央に置く
            var big = GlyphBounds(g, row.Text, _bigFont);
            float top = rect.Top + (rect.Height - big.Height) / 2 - big.Top;
            float bigWidth = g.MeasureString(row.Text, _bigFont, PointF.Empty, StringFormat.GenericTypographic).Width;
            using (var trim = new StringFormat(StringFormat.GenericTypographic)
                   { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                g.DrawString(row.Text, _bigFont, brush, new RectangleF(rect.Left, top, rect.Width, _bigFont.GetHeight(g) + 1), trim);
            }

            // 日付は、大きな文字と重ならずに入るときだけ出す（入らなければ時分秒を優先する）
            float subWidth = row.SubText is null ? 0
                : g.MeasureString(row.SubText, _font, PointF.Empty, StringFormat.GenericTypographic).Width;
            if (row.SubText is string sub && bigWidth + gap * 4 + subWidth <= rect.Width - gap * 2)
            {
                // 日付の下端を、大きな数字の下端にそろえる
                var small = GlyphBounds(g, sub, _font);
                float baseline = top + big.Bottom;
                using var subBrush = row.SubColor is Color sc ? new SolidBrush(sc) : null;
                g.DrawString(sub, _font, subBrush ?? brush, rect.Right - gap * 2 - subWidth, baseline - small.Bottom, StringFormat.GenericTypographic);
            }
        }
    }

    /// <summary>
    /// 行の文字のうち SubText の部分だけを SubColor で描く（サイバーパンクの時刻の日付・アラームの設定時刻）。行に収まらない（「…」で
    /// 省略する）ときと、塗り分ける部分が無いときは描かずに false を返す（呼び出し側が 1 色で省略して描く）。
    /// </summary>
    private bool DrawTinted(Graphics g, Row row, Brush brush, RectangleF rect, StringFormat sf)
    {
        if (row.SubColor is not Color color || row.SubText is not string part
            || row.Text.LastIndexOf(part, StringComparison.Ordinal) is not (var at and >= 0)
            || g.MeasureString(row.Text, _font, PointF.Empty, sf).Width > rect.Width)
        {
            return false;
        }

        using var tint = new SolidBrush(color);
        float x = rect.Left;
        foreach (var (text, b) in new[] { (row.Text[..at], brush), (part, (Brush)tint), (row.Text[(at + part.Length)..], brush) })
        {
            if (text.Length == 0) continue;
            g.DrawString(text, _font, b, new RectangleF(x, rect.Top, rect.Right - x, rect.Height), sf);
            x += g.MeasureString(text, _font, PointF.Empty, sf).Width;
        }

        return true;
    }

    /// <summary>文字を (0,0) から描いたときの、実際の字形が占める範囲（ピクセル）。</summary>
    private static RectangleF GlyphBounds(Graphics g, string text, Font font)
    {
        using var path = new GraphicsPath();
        float em = font.SizeInPoints * g.DpiY / 72f;
        path.AddString(text, font.FontFamily, (int)font.Style, em, PointF.Empty, StringFormat.GenericTypographic);
        return path.GetBounds();
    }

    private static void DrawThemeBar(Graphics g, Rectangle r, Row row, double fraction, byte alpha, bool cyber)
    {
        Color fill = row.GradientBar ? HeatColor(fraction) : row.BarColor;
        using var track = new SolidBrush(Color.FromArgb(alpha, fill.R / 4 + 7, fill.G / 4 + 8, fill.B / 4 + 16));
        using var bar = new SolidBrush(Color.FromArgb(alpha, fill));
        if (!cyber)
        {
            g.FillRectangle(track, r);
            g.FillRectangle(bar, r.Left, r.Top, (float)(r.Width * fraction), r.Height);
            return;
        }

        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        path.AddPolygon(new Point[] { r.Location, new(r.Right - 1, r.Top),
            new(r.Right - 1 - r.Height / 2, r.Bottom - 1), new(r.Left, r.Bottom - 1) });
        g.FillPath(track, path);
        g.SetClip(new RectangleF(r.Left, r.Top, (float)(r.Width * fraction), r.Height), CombineMode.Intersect);
        g.FillPath(bar, path);
        g.Restore(state);
        using var edge = new Pen(Color.FromArgb(alpha, ControlPaint.Light(fill, .5f)));
        var border = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.DrawPath(edge, path);
        g.Restore(border);
    }

    internal static Color ThemeBackground(OverlayTheme theme) => theme switch
    {
        OverlayTheme.SciFi => Color.FromArgb(3, 17, 30),
        OverlayTheme.Cyberpunk => Color.FromArgb(20, 7, 27),
        _ => Background,
    };

    internal static GraphicsPath FramePath(Size size, int pad)
    {
        int w = size.Width - 1, h = size.Height - 1;
        int c = Math.Min(pad, Math.Min(w, h) / 3);
        var path = new GraphicsPath();
        path.AddPolygon(new Point[] { new(c, 0), new(w-c, 0), new(w, c), new(w, h-c),
            new(w-c, h), new(c, h), new(0, h-c), new(0, c) });
        return path;
    }

    internal static void DrawFrame(Graphics g, Size size, byte alpha, bool cyber, int pad)
    {
        if (size.Width < 16 || size.Height < 12) return;
        var state = g.Save();
        using var path = FramePath(size, pad);

        g.SetClip(path, CombineMode.Intersect);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = size.Width - 1, h = size.Height - 1;
        float p = Math.Min(pad, Math.Min(w / 12f, h / 3f));
        using var back = new SolidBrush(Color.FromArgb(alpha, ThemeBackground(cyber ? OverlayTheme.Cyberpunk : OverlayTheme.SciFi)));
        g.FillRectangle(back, 0, 0, size.Width, size.Height);
        using var rim = new Pen(Color.FromArgb(alpha, cyber ? Color.FromArgb(174, 87, 164) : Color.Turquoise), Math.Max(2, p * .16f));
        if (cyber)
        {
            DrawCyberCorner(g, w, h, p, alpha, Color.FromArgb(255, 12, 192));
            var rotation = g.Save();
            g.TranslateTransform(w, h);
            g.RotateTransform(180);
            DrawCyberCorner(g, w, h, p, alpha, Color.Cyan);
            g.Restore(rotation);
        }
        else
        {
            DrawSciFiInner(g, w, h, p, Math.Min(pad, Math.Min(w, h) / 3), alpha, rim.Color);
        }
        g.DrawPath(rim, path);
        g.Restore(state);
    }

    /// <summary>SF 枠の内側：外枠に沿う細い二重線、四隅のブラケット、各辺の中央の太線。</summary>
    private static void DrawSciFiInner(Graphics g, float w, float h, float p, int c, byte alpha, Color rim)
    {
        float i = p * .42f;
        float k = i * (MathF.Sqrt(2) - 1); // 斜めの辺を i だけ内側へずらしたときの角のずれ
        float a = c + k;
        PointF[] inner = [new(a, i), new(w-a, i), new(w-i, a), new(w-i, h-a),
            new(w-a, h-i), new(a, h-i), new(i, h-a), new(i, a)];
        using (var line = new Pen(Color.FromArgb(alpha * 2 / 5, rim), Math.Max(1, p * .06f)))
        {
            g.DrawPolygon(line, inner);
        }

        // 四隅のブラケット（斜めの辺と、その両側を少しだけ太く）
        float len = Math.Min(p * 1.6f, Math.Min(w, h) * .18f);
        using (var bracket = new Pen(Color.FromArgb(alpha, rim), Math.Max(1.5f, p * .12f)) { LineJoin = LineJoin.Miter })
        {
            g.DrawLines(bracket, new PointF[] { new(i, a+len), new(i, a), new(a, i), new(a+len, i) });
            g.DrawLines(bracket, new PointF[] { new(w-a-len, i), new(w-a, i), new(w-i, a), new(w-i, a+len) });
            g.DrawLines(bracket, new PointF[] { new(w-i, h-a-len), new(w-i, h-a), new(w-a, h-i), new(w-a-len, h-i) });
            g.DrawLines(bracket, new PointF[] { new(a+len, h-i), new(a, h-i), new(i, h-a), new(i, h-a-len) });
        }

        // 各辺の中央の太線。左右は鏡写しで同じ画素になるよう整数で塗る
        int bar = Math.Max(2, (int)Math.Round(p * .16f));
        int left = (int)Math.Round(i - bar / 2f);
        int sideLen = (int)Math.Round(Math.Min(p * 2.5f, h * .3f));
        int sideTop = ((int)h + 1 - sideLen) / 2;
        int topLen = (int)Math.Round(Math.Min(p * 5, w * .2f));
        int topLeft = ((int)w + 1 - topLen) / 2;
        using var fill = new SolidBrush(Color.FromArgb(alpha, rim));
        var mode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(fill, left, sideTop, bar, sideLen);
        g.FillRectangle(fill, (int)w + 1 - left - bar, sideTop, bar, sideLen);
        g.FillRectangle(fill, topLeft, left, topLen, bar);
        g.FillRectangle(fill, topLeft, (int)h + 1 - left - bar, topLen, bar);
        g.SmoothingMode = mode;
    }

    private static void DrawCyberCorner(Graphics g, float w, float h, float p, byte alpha, Color light)
    {
        float d = p * .38f;
        float end = Math.Min(3*p, h * .38f);
        using var metal = new LinearGradientBrush(new PointF(0, 0), new PointF(0, p),
            Color.FromArgb(alpha, 70, 40, 76), Color.FromArgb(alpha, 26, 16, 35));
        using var seam = new Pen(Color.FromArgb(alpha, 131, 72, 135), Math.Max(1, p * .06f));
        PointF[] plate = [new(w-5*p, 0), new(w-p, 0), new(w, p), new(w, end-d),
            new(w-d, end), new(w-d, p), new(w-p, p), new(w-6*p, p)];
        g.FillPolygon(metal, plate);
        g.DrawPolygon(seam, plate);
        using var yellow = new SolidBrush(Color.FromArgb(alpha, Color.Gold));
        for (int i = 0; i < 3; i++)
        {
            float x = w - (1.85f + .93f*i)*p;
            g.FillPolygon(yellow, new PointF[] { new(x, .16f*p), new(x+.52f*p, .16f*p),
                new(x-.08f*p, .84f*p), new(x-.60f*p, .84f*p) });
        }


        PointF[] rail = [new(4.4f*p, d), new(p+d/2, d), new(d, p+d/2), new(d, end)];
        float a = h*.55f, b = h - end;
        PointF[] cap = [new(3.6f*p, 0), new(4.4f*p, 0), new(5.2f*p, .8f*p),
            new(4.4f*p, .8f*p)];
        g.FillPolygon(metal, cap);
        g.DrawPolygon(seam, cap);
        for (int i = 4; i >= 1; i--)
        {
            using var pen = new Pen(Color.FromArgb(alpha, light.R/i, light.G/i, light.B/i),
                Math.Max(1.25f, p * .16f * i)) { LineJoin = LineJoin.Miter };
            g.DrawLines(pen, rail);
            g.DrawLine(pen, d, a, d, b);
        }
        PointF[] panel = [new(0, end-d), new(d, end), new(d, a), new(0, a+d)];
        g.FillPolygon(metal, panel);
        g.DrawPolygon(seam, panel);
    }

    // ---- メモ欄のボタン ----

    /// <summary>メモ欄のボタンを出す（null なら消す）。above はメモ欄をオーバーレイの上に出しているか。</summary>
    public void SetMemoButtons(IReadOnlyList<MemoButton>? buttons, bool above)
    {
        bool same = above == _memoAbove
            && (buttons is null ? _memoButtons is null : _memoButtons is not null && buttons.SequenceEqual(_memoButtons));
        if (same)
        {
            return;
        }

        if (buttons is null || above != _memoAbove)
        {
            _memoOwnRow = false; // 閉じた・置く側が変わったら、行を足すかを決め直す
        }

        _memoButtons = buttons;
        _memoAbove = above;
        if (buttons is null)
        {
            _hotButton = -1;
            _buttonTip.SetToolTip(this, null);
        }

        ApplyLayout();
        Render();
    }

    /// <summary>ボタンを置く行の文字がボタンにかかるなら、ボタン用の行を足す（一度足したらメモ欄を閉じるまで保つ）。</summary>
    private void DecideMemoRow()
    {
        if (_memoButtons is null || _memoOwnRow)
        {
            return;
        }

        var rows = BaseRows;
        if (rows.Length == 0)
        {
            _memoOwnRow = true;
            return;
        }

        var row = _memoAbove ? rows[0] : rows[^1];
        if (row.Big || row.Analog || row.Kind == OverlayRows.Timer)
        {
            _memoOwnRow = true; // 大きな文字の行・アナログ時計・タイマーの行にはボタンを重ねない
            return;
        }

        var size = SizeFor(RowsHeight(rows), CurrentPreview);
        var rect = new Rectangle(Pad, 0, size.Width - Pad * 2, RowHeight - Gap);
        var buttons = MemoLayout.ButtonRects(rect, _memoButtons.Count, Gap);
        int textRight = rect.Left + Gap * 2 + TextRenderer.MeasureText(row.Text, _font, Size.Empty, TextFormatFlags.NoPadding).Width;
        _memoOwnRow = MemoLayout.ButtonsNeedOwnRow(textRight, buttons[^1].Left, Gap * 2);
    }

    /// <summary>ボタンの位置（クライアント座標）。出していなければ空。</summary>
    private Rectangle[] MemoButtonRects(Row[] rows, bool preview, bool previewOnTop, Size size)
    {
        if (_memoButtons is null || rows.Length == 0)
        {
            return [];
        }

        int offsetY = preview && previewOnTop ? PreviewBox(RowsHeight(rows), size, true).Bottom : 0;
        int i = _memoAbove ? 0 : rows.Length - 1;
        var row = new Rectangle(Pad, offsetY + Pad + RowTop(rows, i), size.Width - Pad * 2, RowHeight - Gap);
        return MemoLayout.ButtonRects(row, _memoButtons.Count, Gap);
    }

    private int HitMemoButton(Point client)
    {
        var rects = MemoButtonRects(CurrentRows, CurrentPreview, PreviewOnTop, ClientSize);
        return Array.FindIndex(rects, r => r.Contains(client));
    }

    internal static Color MarkdownActiveColor(OverlayTheme theme) => theme switch
    {
        OverlayTheme.SciFi => Color.Turquoise,
        OverlayTheme.Cyberpunk => Color.HotPink,
        _ => Color.Gold,
    };

    internal static float MarkdownLabelFontSize(Graphics g, int width, int height)
    {
        float size = Math.Max(1f, height * 0.51f);
        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        using var font = new Font("Yu Gothic UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
        float measured = g.MeasureString("MD", font, int.MaxValue, format).Width;
        return Math.Max(1f, Math.Min(size, size * Math.Max(1, width - 4) / Math.Max(1f, measured)));
    }

    private void DrawMemoButtons(Graphics g, Row[] rows, bool preview, bool previewOnTop, Size size)
    {
        var rects = MemoButtonRects(rows, preview, previewOnTop, size);
        if (rects.Length == 0 || _memoButtons is null)
        {
            return;
        }

        float px = Math.Max(6f, rects[0].Height * 0.6f);
        if (_iconFont is null || Math.Abs(_iconFont.Size - px) > 0.01f)
        {
            _iconFont?.Dispose();
            _iconFont = new Font("Segoe MDL2 Assets", px, GraphicsUnit.Pixel);
        }

        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        for (int i = 0; i < rects.Length; i++)
        {
            var b = _memoButtons[i];
            // 下地は行と同じ透過度で塗る（バーの上に重なっても記号が読めるように）。重ね塗りで濃くならないよう SourceCopy
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var back = new SolidBrush(Color.FromArgb(RowAlpha, b.Glyph == "MD" && b.Active ? MarkdownActiveColor(_theme) : _theme == OverlayTheme.Classic ? (i == _hotButton && b.Enabled ? ButtonHot : ButtonBack)
                : i == _hotButton && b.Enabled ? Color.Teal : _theme == OverlayTheme.Cyberpunk ? Color.FromArgb(110, 12, 83) : Color.FromArgb(12, 62, 79))))
            {
                g.FillRectangle(back, rects[i]);
            }

            g.CompositingMode = CompositingMode.SourceOver;
            using var fore = new SolidBrush(b.Glyph == "MD" && b.Active ? Color.Black : b.Enabled ? Normal : Color.FromArgb(90, 90, 96));
            if (b.Glyph == "MD")
            {
                using var mdFont = new Font("Yu Gothic UI", MarkdownLabelFontSize(g, rects[i].Width, rects[i].Height), FontStyle.Bold, GraphicsUnit.Pixel);
                using var mdCenter = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                if (b.Active) { using var highlight = new Pen(Normal); g.DrawRectangle(highlight, Rectangle.Inflate(rects[i], -1, -1)); }
                g.DrawString(b.Glyph, mdFont, fore, rects[i], mdCenter);
            }
            else g.DrawString(b.Glyph, _iconFont, fore, rects[i], center);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_resizing)
        {
            // タイマーの行で保存値より広く出しているときは、見えている幅からドラッグする。動かさなければ保存値のまま
            int chars = OverlayWidth.Drag(_resizeShownChars, Cursor.Position.X - _resizeStartX, CharWidth);
            ResizeTo(chars == _resizeShownChars ? _resizeStartChars : chars);
            return;
        }

        SetHotButton(HitMemoButton(e.Location));
        SetHotTimerButton(HitTimerButton(e.Location));
        TrackClockHover(e.Location);
        // 右端の枠に乗せたら左右の矢印にして、掴めることを示す
        Cursor = OnRightEdge(e.Location) ? Cursors.SizeWE : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            ReleaseTimerButton(e.Location);
        }

        EndResize();
    }

    // ほかの窓に入力を取られたとき（Alt+Tab など）も、掴んだ状態を残さない
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (MouseButtons.HasFlag(MouseButtons.Left))
        {
            CancelTimerPress(); // 押したままキャプチャを失った（離した場合は OnMouseUp で扱う）
        }

        EndResize();
    }

    // ---- 横幅（右端の枠のドラッグ） ----

    /// <summary>右端の枠の掴める幅。枠の装飾の幅（Pad）と、細い標準の枠でも掴める最低限の幅の大きいほう。</summary>
    private int GripWidth => Math.Max(Pad, (int)Math.Round(6 * _scale));

    private bool OnRightEdge(Point client) => OverlayWidth.IsRightEdge(client.X, ClientSize.Width, GripWidth)
        && client.Y >= 0 && client.Y < ClientSize.Height;

    /// <summary>1 文字の幅（ピクセル）。ドラッグの移動量を文字数に直すのに使う。</summary>
    private double CharWidth => TextRenderer.MeasureText(new string('0', RowChars), _font).Width / (double)RowChars;

    /// <summary>右端の枠を押した。ダブルクリックなら既定の幅に戻し、そうでなければ掴む。</summary>
    private void PressRightEdge()
    {
        long now = _clock.ElapsedMilliseconds;
        var pos = Cursor.Position;
        bool dbl = OverlayMode.IsDoubleClick(_edgeLastMs, _edgeLastPos, now, pos,
            SystemInformation.DoubleClickTime, SystemInformation.DoubleClickSize);
        _clicks.Reset(); // 枠の操作は、表示モードの切り替え・メモ欄の出し入れに数えない
        _doubleClickTimer.Stop();
        if (dbl)
        {
            _edgeLastMs = long.MinValue / 2; // 3 回目は新しい 1 回目
            ResizeTo(OverlayWidth.DefaultChars);
            KeepOnScreen();
            WidthCommitted?.Invoke(this, 0);
            AppLog.Write("overlay: 幅を既定に戻した");
            return;
        }

        _edgeLastMs = now;
        _edgeLastPos = pos;
        _resizing = true;
        _resizeStartX = pos.X;
        _resizeStartChars = _widthChars;
        _resizeShownChars = Math.Max(_widthChars, Math.Min(OverlayWidth.MaxChars, (int)Math.Ceiling((ClientSize.Width - Pad * 2) / CharWidth - 0.5)));
        Capture = true;
        Cursor = Cursors.SizeWE;
        Render(); // 掴んでいる間は右端を光らせる
    }

    private void EndResize()
    {
        if (!_resizing)
        {
            return;
        }

        _resizing = false;
        Capture = false;
        KeepOnScreen();
        Render();
        if (_widthChars != _resizeStartChars)
        {
            WidthCommitted?.Invoke(this, _widthChars);
            AppLog.Write($"overlay: 幅 {_resizeStartChars} -> {_widthChars} 文字");
        }

        _hoverClock.Restart(); // 離した後も乗せたままなら、また待ってから広げる
    }

    private void ResizeTo(int chars)
    {
        if (chars == _widthChars)
        {
            return;
        }

        _widthChars = chars;
        _previewDirty = true;
        ApplyLayout();
        Render();
    }

    /// <summary>settings.json を外部で編集したときの反映（文字数。0 は既定）。</summary>
    public void SetWidthChars(int chars)
    {
        if (_resizing)
        {
            return;
        }

        ResizeTo(OverlayWidth.Effective(chars));
        KeepOnScreen();
    }

    /// <summary>掴んでいる間の右端の印。テーマの色で、右端の枠の内側に縦線を引く。</summary>
    private void DrawResizeGrip(Graphics g, Size size)
    {
        if (!_resizing)
        {
            return;
        }

        Color accent = _theme switch
        {
            OverlayTheme.SciFi => Color.Cyan,
            OverlayTheme.Cyberpunk => Color.FromArgb(255, 70, 200),
            _ => Color.LightSkyBlue,
        };
        int w = Math.Max(2, (int)Math.Round(3 * _scale));
        int x = size.Width - Math.Max(w, GripWidth / 2) - 1;
        g.CompositingMode = CompositingMode.SourceCopy;
        using var brush = new SolidBrush(accent);
        g.FillRectangle(brush, x, Pad, w, Math.Max(1, size.Height - Pad * 2));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        StopClockHover();
        SetHotButton(-1);
        SetHotTimerButton(-1);
    }

    private void SetHotButton(int index)
    {
        if (index == _hotButton)
        {
            return;
        }

        _hotButton = index;
        _buttonTip.SetToolTip(this, index >= 0 && _memoButtons is { } list ? list[index].Tip : null);
        Render();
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

        ApplyScale(NextScale(_scale, e.Delta, _mode == DisplayMode.TimerOnly), raiseEvent: true);
    }

    private void ApplyScale(double next, bool raiseEvent, bool refresh = false)
    {
        if (!refresh && next == _scale)
        {
            return;
        }

        _scale = next;
        var old = _font;
        _font = MakeFont(_scale);
        old.Dispose();
        var oldBig = _bigFont;
        _bigFont = MakeFont(_scale, BigFontRatio);
        oldBig.Dispose();
        UpdateBigRowHeight();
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
    /// 収める画面は左上の位置で決める（無ければ一番近い画面）。窓の大部分が重なる画面で決めると、下に別のモニターが
    /// あるとき、タスクバーの上から下へ伸びた窓が下のモニターへ移ってしまう（実機で確認した）。
    /// </summary>
    private void KeepOnScreen()
    {
        if (_expanded)
        {
            return; // 広げている間の位置は Expand が画面内に決める。戻したときの位置を保存し直さない
        }

        var p = ClampIntoArea(Bounds, Screen.FromPoint(Location).Bounds);
        if (p != Location)
        {
            Location = p;
            if (IsHoldingLocation)
            {
                AppLog.Write($"overlay: 起動直後なので画面内へ寄せた位置（{p.X},{p.Y}）は保存しない");
            }
            else
            {
                LocationCommitted?.Invoke(this, Location);
            }
        }
    }

    /// <summary>
    /// 自動起動の直後に呼ぶ。<see cref="StartupHoldDuration"/> の間、画面内へ押し戻した位置を保存せず、
    /// 画面構成が変わって saved が画面内に戻ったら saved へ戻す。
    /// </summary>
    public void HoldSavedLocation(Point saved)
    {
        _heldLocation = saved;
        _holdClock.Restart();
    }

    private bool IsHoldingLocation
    {
        get
        {
            if (_heldLocation is null)
            {
                return false;
            }

            if (_holdClock.Elapsed < StartupHoldDuration)
            {
                return true;
            }

            _heldLocation = null; // 時間切れ。以後は通常どおり補正した位置を保存する
            return false;
        }
    }

    /// <summary>ユーザーの操作で決まった位置を保存する。起動直後の保留はやめる。</summary>
    private void CommitLocation()
    {
        _heldLocation = null;
        LocationCommitted?.Invoke(this, Location);
    }

    /// <summary>
    /// 保留中の保存位置へ戻すなら、その位置。saved の左上がどの画面にも入らない（まだモニターが揃っていない）か、
    /// すでにその位置にいるなら null。画面内かの判定は起動時の InitialLocation と同じく画面全体で行う（タスクバーの上も画面内）。
    /// </summary>
    internal static Point? HeldLocationToRestore(Point? saved, Point current, IEnumerable<Rectangle> screens)
    {
        if (saved is not Point p || p == current)
        {
            return null;
        }

        return screens.Any(sc => sc.Contains(p)) ? p : null;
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
        StopClockHover();
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        // 通知の解除。解除のクリックは、ダブルクリック・トリプルクリックに数えない（ボタンの上なら、ボタンも効かせる）
        if (TimerResetOnClick?.Invoke() == true) return;
        bool dismissed = DismissAlert();
        if (dismissed)
        {
            _clicks.Reset();
            _firstClickWasClock = false;
            _pendingClockDoubleClick = false;
        }

        if (HitTimerButton(e.Location) is int button and >= 0)
        {
            _firstClickWasClock = false;
            _pendingClockDoubleClick = false;
            PressTimerButton((TimerButton)button);
            return;
        }

        if (HitMemoButton(e.Location) is int hit and >= 0 && _memoButtons is { } buttons)
        {
            // メモ欄のボタン。ドラッグ・ダブルクリックの数には入れない
            if (buttons[hit].Enabled)
            {
                buttons[hit].Click();
            }

            return;
        }

        if (OnRightEdge(e.Location))
        {
            _firstClickWasClock = false;
            _pendingClockDoubleClick = false;
            // 右端の枠は幅の変更。広げている間もそのままの大きさで変える（戻すとカーソルの下から枠が逃げる）
            PressRightEdge();
            return;
        }

        Collapse(); // ドラッグは元の大きさで行う（離した後、乗せたままなら広げ直す）
        bool clickedClock = HitClockRow(e.Location);
        int clicks = dismissed ? 0 : _clicks.Press(_clock.ElapsedMilliseconds, Cursor.Position, SystemInformation.DoubleClickTime,
            SystemInformation.DoubleClickSize);
        if (clicks == 1)
        {
            _firstClickWasClock = clickedClock;
        }

        if (clicks == 2)
        {
            _pendingClockDoubleClick = clickedClock && _firstClickWasClock;
            _firstClickWasClock = false;
            // 3 回目が来るかもしれないので、すぐには切り替えない（切り替えると窓の大きさが変わり、3 回目が窓の外に落ちる）
            _doubleClickTimer.Interval = Math.Max(1, SystemInformation.DoubleClickTime);
            _doubleClickTimer.Stop();
            _doubleClickTimer.Start();
            return;
        }

        if (clicks == ClickCounter.Max)
        {
            _doubleClickTimer.Stop(); // ダブルクリックの切り替えは取り消す
            _pendingClockDoubleClick = false;
            _firstClickWasClock = false;
            MemoToggleRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Activate(); // Ctrl+ホイールを受け取れるよう前面化する
        const int WM_NCLBUTTONDOWN = 0xA1;
        const int HTCAPTION = 0x2;
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero); // ドラッグ終了まで戻らない
        CommitLocation();
        _hoverClock.Restart(); // 離した後も乗せたままなら、また待ってから広げる
    }

    /// <summary>ダブルクリックの後、3 回目が来ないまま時間が過ぎた。表示モードを切り替える。</summary>
    private void ConfirmDoubleClick()
    {
        _doubleClickTimer.Stop();
        _clicks.Reset(); // この後の押下は、新しい 1 回目
        if (_pendingClockDoubleClick)
        {
            _pendingClockDoubleClick = false;
            ClockAlarmRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        DisplayModeToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool HitClockRow(Point point)
    {
        var rows = CurrentRows;
        int i = Array.FindIndex(rows, row => row.Kind == OverlayRows.Clock);
        if (i < 0) return false;
        int offsetY = CurrentPreview && PreviewOnTop ? PreviewBox(RowsHeight(rows), ClientSize, true).Bottom : 0;
        var rect = new Rectangle(Pad, offsetY + Pad + RowTop(rows, i), ClientSize.Width - Pad * 2, HeightOf(rows[i]) - Gap);
        return rect.Contains(point);
    }

    private void TrackClockHover(Point point)
    {
        if (!Visible || MenuOpen || CompanionUiOpen || MouseButtons != MouseButtons.None
            || !HitClockRow(point) || OnRightEdge(point) || HitMemoButton(point) >= 0)
        {
            StopClockHover();
            return;
        }

        if (!_clockHoverElapsed.IsRunning)
        {
            _clockHoverElapsed.Start();
            _clockHoverTimer.Start();
        }

        if (_clockTipVisible || _clockHoverElapsed.ElapsedMilliseconds < ClockHoverDelayMs) return;

        _clockTip.Show(PacificStandardTimeText(DateTimeOffset.UtcNow), this, point.X, point.Y + Cursor.Size.Height);
        _clockTipVisible = true;
    }

    private void StopClockHover()
    {
        if (!_clockHoverElapsed.IsRunning) return;

        _clockHoverElapsed.Reset();
        _clockHoverTimer.Stop();
        if (_clockTipVisible)
        {
            _clockTip.Hide(this);
            _clockTipVisible = false;
        }
    }

    // ---- 表示モードとマウスオーバー ----

    public void SetDisplayMode(DisplayMode mode, bool commitScale = true)
    {
        if (mode == _mode)
        {
            return;
        }

        Collapse(); // マウスオーバーで広げた分を戻してから切り替える
        var before = Bounds;
        var screen = Screen.FromRectangle(before).Bounds; // 大きさを変える前の画面（伸ばした後だと隣のモニターになることがある）
        _mode = mode;
        if (mode != DisplayMode.TimerOnly && _scale > MaxScale)
            ApplyScale(MaxScale, raiseEvent: commitScale);
        _hoverTimer.Stop();
        RefreshRowSets();
        ApplyLayout();
        var p = OverlayMode.AnchorResize(before, Size, screen);
        if (p != Location)
        {
            Location = p;
            CommitLocation();
        }

        UpdateClockTimer();
        Render();
        StartHoverIfOver(); // ダブルクリックで最小表示にした直後も、乗せたままなら広げる
    }

    public void SetHoverDelay(int ms) => _hoverDelayMs = ms;

    /// <summary>最小表示中にマウスを乗せたら広げるか。広げている最中に止めたら、すぐ最小表示に戻す。</summary>
    public void SetHoverExpand(bool enabled)
    {
        if (_hoverExpand == enabled) return;
        _hoverExpand = enabled;
        if (enabled)
        {
            StartHoverIfOver(); // すでに乗っていると MouseEnter が来ないことがある
            return;
        }

        _hoverTimer.Stop();
        Collapse();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        TrackClockHover(PointToClient(Cursor.Position));
        if (OverlayMode.ExpandsOnHover(_mode, _hoverExpand) && !_hoverTimer.Enabled)
        {
            StartHover();
        }
    }

    private void StartHoverIfOver()
    {
        if (OverlayMode.ExpandsOnHover(_mode, _hoverExpand) && Visible && Bounds.Contains(Cursor.Position))
        {
            StartHover();
        }
    }

    private void StartHover()
    {
        _hoverClock.Restart();
        _hoverTimer.Start();
    }

    /// <summary>右クリックメニュー（トレイと共用）を開いている。サブメニューはこれが開いている間だけ出る。</summary>
    private bool MenuOpen => ContextMenuStrip is { IsDisposed: false, Visible: true };
    internal bool CompanionUiOpen;

    private void TrackHover()
    {
        if (MenuOpen)
        {
            // メニューを開いている間は広げも戻しもしない。カーソルがメニューへ移った途端に縮めると、
            // メニューだけが広げた窓の位置に取り残され、オーバーレイと離れた場所に出たように見える（Issue #20）。
            // 閉じた後の確認で、外れていれば戻す（乗せたままなら、また待ってから広げる）
            _hoverClock.Restart();
            return;
        }

        if (_press is not null)
        {
            return; // タイマーのボタンを押している間は、広げも戻しもしない（ボタンが動かないように）
        }

        if (_resizing)
        {
            _hoverClock.Restart(); // 幅を変えている間は、カーソルが窓の外へ出ても広げも戻しもしない
            return;
        }

        var cursor = Cursor.Position;
        bool over = Bounds.Contains(cursor)
            || (_expanded && _hoverCompanion is { Visible: true } companion && companion.Bounds.Contains(cursor));
        if (_mode != DisplayMode.Compact || !Visible || IsDisposed || !over)
        {
            _hoverTimer.Stop();
            Collapse();
            return;
        }

        if (MouseButtons != MouseButtons.None)
        {
            _hoverClock.Restart(); // 押している間（ドラッグなど）は広げない
            return;
        }

        if (!_expanded && CanExpand && _hoverClock.ElapsedMilliseconds >= _hoverDelayMs)
        {
            if (WouldMoveTimerRow(cursor))
            {
                _hoverClock.Restart(); // タイマーの行に乗せている間は、上へは広げない（ボタンが逃げないように）
                return;
            }

            _compactBounds = Bounds;
            _expanded = true;
            _previewDirty = true;
            ApplyLayout();
            Render();
        }
    }

    /// <summary>広げた表示を元の大きさ・位置に戻す。広げていなければ何もしない。</summary>
    private void Collapse()
    {
        if (!_expanded)
        {
            return;
        }

        _expanded = false;
        _previewDirty = true;
        ApplyLayout();
        Location = _compactBounds.Location;
        Render();
    }

    // タスクバーも TopMost なので、タスクバーが前に出るとオーバーレイがその下に隠れる。ハンドルができたら見張りを始める
    private TopmostKeeper? _topmostKeeper;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _topmostKeeper ??= new TopmostKeeper(this, () => MenuOpen || CompanionUiOpen);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopClockHover();
            _clockHoverTimer.Dispose();
            _clockTip.Dispose();
            _topmostKeeper?.Dispose();
            _slideTimer.Dispose();
            _animTimer.Dispose();
            _displayTimer.Dispose();
            _hoverTimer.Dispose();
            _doubleClickTimer.Dispose();
            _buttonTip.Dispose();
            _iconFont?.Dispose();
            _playlist.Dispose();
            _previewLayer?.Dispose();
            _font.Dispose();
            _bigFont.Dispose();
            _clockTimer.Dispose();
            DisposeTimerResources();
        }

        base.Dispose(disposing);
    }
}
