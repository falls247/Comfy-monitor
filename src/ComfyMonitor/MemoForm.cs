using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// オーバーレイのボタン 1 つ分（メモ欄の操作）。Click は UI スレッドで呼ぶ。
/// 同じ内容なら等しくなるよう、Click には毎回同じデリゲートを渡す（作り直すと再描画が増える）。
/// </summary>
internal sealed record MemoButton(string Glyph, string Tip, bool Enabled, Action Click);

/// <summary>
/// オーバーレイのトリプルクリックで出すメモ欄（Issue #15）。オーバーレイの上か下に付けて出し、幅はオーバーレイと同じ。
/// オーバーレイから遠い側の縁をドラッグすると高さだけ変わる。入力欄は全面を文字に使う。
/// 操作のボタン（全消去・元に戻す・コピー・カット）はメモ欄の中ではなく、メモ欄に接するオーバーレイの行の右端に出す
/// （<see cref="OverlayForm.SetMemoButtons"/>）。
/// 透過：オーバーレイと同じ透過度を窓全体にかける（Form.Opacity）。子のコントロールを置く窓はピクセルごとのα値を持てないので、
/// 文字も同じだけ透ける。読めなくならないよう <see cref="MinOpacity"/> より薄くはしない。
/// スクロールバーは Windows 標準の白いものが浮くので出さず、細いバーを自前で描く。
/// 内容は %APPDATA%\ComfyMonitor\memo.txt に保存し、次に起動したときも残す。高さは settings.json の MemoHeight。
/// </summary>
internal sealed class MemoForm : Form
{
    public const int MinHeight = 60; // 倍率 1 のときの高さの下限（MemoHeight も倍率 1 の値で持つ）
    private const float BaseFontSize = 10f; // 倍率 1 のときの文字の大きさ（オーバーレイの行と同じ 10pt）
    public const double MinOpacity = 0.5;
    private const int GripSize = 6;
    private const int ScrollBarWidth = 4;
    private const int ScrollBarGap = 2;

    private static readonly Color Back = Color.FromArgb(24, 24, 28); // オーバーレイの行の下地と同じ色
    private static readonly Color GripColor = Color.FromArgb(70, 70, 80);

    // Segoe MDL2 Assets のアイコン（Windows 10/11 に標準で入っている）
    private const string CutGlyph = "\uE8C6";
    private const string CopyGlyph = "\uE8C8";
    private const string UndoGlyph = "\uE7A7";
    private const string DeleteGlyph = "\uE74D";
    private const string DoneGlyph = "\uE73E";

    private readonly OverlayForm _anchor;
    private OverlayTheme _theme;
    private readonly MemoTextBox _box;
    private readonly Panel _grip;
    private readonly Panel _body;
    private readonly MemoScrollBar _scroll;
    private Font _textFont = new("Yu Gothic UI", BaseFontSize);
    private double _scale = 1.0; // オーバーレイの拡大率（Ctrl+ホイール）。文字・高さ・縁の太さに掛ける
    private readonly Action _cutAction;
    private readonly Action _copyAction;
    private readonly Action _undoAction;
    private readonly Action _clearAction;
    private bool _copiedMark; // コピーした直後、少しの間だけコピーのボタンを印に変える

    private readonly MemoHistory _history = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 700 };
    private MemoState _current;
    private bool _suppress;      // プログラムから文字を変えている間（履歴に積まない）
    private bool _nextIsAction;  // 次の変更が貼り付け・カット（Ctrl+V など）。入力とまとめない
    private bool _dirty;
    private bool _closing;

    private int _height;   // 使う人が決めた高さ（倍率 1 の値）。画面に入らないときは縮めて出すが、この値は変えない
    private bool _above;   // オーバーレイの上に出しているか
    private bool _dragging;
    private int _dragStartY;
    private int _dragStartHeight;

    /// <summary>縁のドラッグで高さを変え終えた（保存は受け取る側が行う）。</summary>
    public event EventHandler<int>? HeightCommitted;

    /// <summary>全消去の前に確かめるか（settings.json の ConfirmMemoClear）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ConfirmClear { get; set; } = true;

    public MemoForm(OverlayForm anchor, int height, double opacity, double scale)
    {
        _anchor = anchor;
        _height = Math.Max(MinHeight, height);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Back;
        KeyPreview = true;
        Text = "ComfyMonitor メモ";
        SetOpacity(opacity);
        _scale = OverlayForm.ClampScale(scale);
        _textFont = MakeFont(_scale);

        _box = new MemoTextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            WordWrap = true,
            ScrollBars = ScrollBars.None, // 細いバー（_scroll）を自前で出す
            BorderStyle = BorderStyle.None,
            BackColor = Back,
            ForeColor = Color.Gainsboro,
            Font = _textFont,
            MaxLength = 1_000_000,
        };
        _box.TextChanged += (_, _) => OnTextChanged();
        _box.KeyDown += OnBoxKeyDown;
        _box.ViewChanged += (_, _) => UpdateScrollBar();
        _box.UndoRequested += (_, _) => Undo();
        _box.ContextMenuStrip = BuildEditMenu();

        _scroll = new MemoScrollBar { Width = ScrollBarWidth, BackColor = Back };
        _scroll.Scrolled += (_, y) => ScrollTo(y);

        _grip = new Panel { Height = GripHeight, BackColor = GripColor, Cursor = Cursors.SizeNS };
        _grip.MouseDown += OnGripDown;
        _grip.MouseMove += OnGripMove;
        _grip.MouseUp += OnGripUp;

        _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 4, 2, 4), BackColor = Back };
        _body.Controls.Add(_box);
        _body.Controls.Add(_scroll);
        _body.MouseDown += OnGripDown;
        _body.MouseMove += OnGripMove;
        _body.MouseUp += OnGripUp;
        _body.SizeChanged += (_, _) => { LayoutBody(); UpdateFrameRegion(); _body.Invalidate(); };
        _body.LocationChanged += (_, _) => UpdateFrameRegion();
        _body.Paint += (_, e) =>
        {
            if (_theme != OverlayTheme.Classic)
                OverlayForm.DrawFrame(e.Graphics, _body.ClientSize, 255, _theme == OverlayTheme.Cyberpunk, FramePad);
        };
        Controls.Add(_body);
        Controls.Add(_grip);

        _cutAction = Cut;
        _copyAction = Copy;
        _undoAction = Undo;
        _clearAction = ClearAll;

        _saveTimer.Tick += (_, _) => Save();
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copiedMark = false;
            PublishButtons();
        };

        _suppress = true;
        _box.Text = MemoStore.Load();
        _suppress = false;
        _current = Snapshot();

        _anchor.LocationChanged += (_, _) => Reposition();
        _anchor.SizeChanged += (_, _) => Reposition();
        _anchor.VisibleChanged += (_, _) =>
        {
            if (!_anchor.Visible)
            {
                Hide(); // オーバーレイを隠したらメモ欄も隠す（オーナーを隠しても、持ち物の窓は消えない）
            }
        };
        Reposition();
    }

    // Alt+Tab に出さない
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

    /// <summary>出していれば隠し、隠していれば出して入力できるようにする。</summary>
    public void Toggle()
    {
        if (Visible)
        {
            Hide();
            return;
        }

        if (!_anchor.Visible)
        {
            return;
        }

        Reposition();
        Owner ??= _anchor; // 重なり順をオーバーレイの上に保つ
        Show();
        Reposition(); // 初めて出したときは、作った後に大きさが変わることがある
        LayoutBody();
        FocusBox();
        _box.Select(_box.TextLength, 0);
        _box.ScrollToCaret();
    }

    private int ScaledMin => MemoLayout.ScaledHeight(MinHeight, _scale);

    private int GripHeight => Math.Max(4, (int)Math.Round(GripSize * _scale));

    private static Font MakeFont(double scale) => new("Yu Gothic UI", (float)(BaseFontSize * scale));

    /// <summary>
    /// オーバーレイの拡大率に合わせる（Ctrl+ホイール・settings.json）。文字の大きさ、高さ、つかむ縁の太さを同じ倍率にする。
    /// 高さは倍率 1 の値で持つので、拡大してから閉じて開き直しても、同じ倍率なら同じ大きさで出る。
    /// </summary>
    public void SetScale(double scale)
    {
        scale = OverlayForm.ClampScale(scale);
        if (Math.Abs(scale - _scale) < 0.0001)
        {
            return;
        }

        _scale = scale;
        var old = _textFont;
        _textFont = MakeFont(_scale);
        _box.Font = _textFont;
        old.Dispose();
        _grip.Height = GripHeight;
        SetTheme(_theme);
        Reposition();
        LayoutBody();
        if (Visible)
        {
            _box.ScrollToCaret();
        }
    }

    /// <summary>オーバーレイの透過度に合わせる（Alt+ホイール・settings.json）。</summary>
    private int FramePad => OverlayForm.ThemePadding(_scale);

    public void SetTheme(OverlayTheme theme)
    {
        _theme = theme;
        bool classic = theme == OverlayTheme.Classic;
        Color accent = theme == OverlayTheme.Cyberpunk ? Color.DeepPink : Color.Turquoise;
        BackColor = _body.BackColor = _box.BackColor = _scroll.BackColor = OverlayForm.ThemeBackground(theme);
        _box.ForeColor = classic ? Color.Gainsboro : Color.White;
        _grip.Visible = classic;
        _body.Cursor = Cursors.Default;
        _scroll.ForeColor = classic ? Color.FromArgb(95, 95, 108) : accent;
        _body.Padding = classic ? new Padding(6, 4, 2, 4) : new Padding(FramePad);
        LayoutBody();
        UpdateFrameRegion();
        _body.Invalidate(true);
    }

    private void UpdateFrameRegion()
    {
        if (_theme == OverlayTheme.Classic || _body.Width < 16 || _body.Height < 12)
        {
            Region = null;
            return;
        }
        using var path = OverlayForm.FramePath(_body.ClientSize, FramePad);
        var shape = new Region(path);
        shape.Translate(_body.Left, _body.Top);
        Region = shape;
    }

    public void SetOpacity(double opacity) => Opacity = Math.Clamp(opacity, MinOpacity, 1.0);

    /// <summary>settings.json の MemoHeight を外部で変えたとき。</summary>
    public void SetPreferredHeight(int height)
    {
        _height = Math.Max(MinHeight, height);
        Reposition();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        PublishButtons(); // 出している間だけ、オーバーレイにボタンを出す
    }

    private void Reposition()
    {
        if (IsDisposed || _anchor.IsDisposed)
        {
            return;
        }

        var screen = Screen.FromPoint(_anchor.Location).Bounds;
        var (bounds, above) = MemoLayout.Place(_anchor.Bounds, MemoLayout.ScaledHeight(_height, _scale), screen, ScaledMin);
        if (above != _above || _grip.Dock == DockStyle.None)
        {
            _above = above;
            _grip.Dock = above ? DockStyle.Top : DockStyle.Bottom; // つかむ縁はオーバーレイから遠い側
        }

        if (Bounds != bounds)
        {
            Bounds = bounds;
        }

        PublishButtons();
    }

    /// <summary>オーバーレイに出すボタン（右端から 全消去・元に戻す・コピー・カット）を渡す。隠していれば消す。</summary>
    private void PublishButtons()
    {
        if (_anchor.IsDisposed)
        {
            return;
        }

        if (!Visible || IsDisposed)
        {
            _anchor.SetMemoButtons(null, _above);
            return;
        }

        bool any = _box.TextLength > 0;
        _anchor.SetMemoButtons(
        [
            new MemoButton(DeleteGlyph, ConfirmClear ? "全部消す（確認あり）" : "全部消す", any, _clearAction),
            new MemoButton(UndoGlyph, $"元に戻す（Ctrl+Z、{MemoHistory.DefaultCapacity} 回まで。やり直しは Ctrl+Y）", _history.Count > 0, _undoAction),
            new MemoButton(_copiedMark ? DoneGlyph : CopyGlyph, "コピー（選んでいなければ全文）", any, _copyAction),
            new MemoButton(CutGlyph, "カット（選んでいなければ全文）", any, _cutAction),
        ], _above);
    }

    // ---- 入力欄とスクロールバーの配置 ----

    private void LayoutBody()
    {
        var p = _body.Padding;
        int w = _body.ClientSize.Width - p.Horizontal - ScrollBarWidth - ScrollBarGap;
        int h = _body.ClientSize.Height - p.Vertical;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var box = new Rectangle(p.Left, p.Top, w, h);
        if (_box.Bounds != box)
        {
            _box.Bounds = box;
        }

        _scroll.Bounds = new Rectangle(box.Right + ScrollBarGap, box.Top, ScrollBarWidth, box.Height);
        UpdateScrollBar();
    }

    private void UpdateScrollBar()
    {
        if (!_box.IsHandleCreated)
        {
            return;
        }

        int visible = _box.ClientSize.Height / Math.Max(1, _box.LineHeight);
        _scroll.SetThumb(MemoLayout.ScrollThumb(_box.FirstVisibleLine, _box.LineCount, visible, _scroll.Height, 12));
    }

    /// <summary>細いバーをつかんで動かした。y の位置に合う行を先頭にする。</summary>
    private void ScrollTo(int y)
    {
        int visible = _box.ClientSize.Height / Math.Max(1, _box.LineHeight);
        int thumb = MemoLayout.ScrollThumb(0, _box.LineCount, visible, _scroll.Height, 12)?.Height ?? _scroll.Height;
        int first = MemoLayout.FirstLineAt(y, _box.LineCount, visible, _scroll.Height, thumb);
        _box.ScrollLines(first - _box.FirstVisibleLine);
    }

    // ---- 高さの変更（縁のドラッグ） ----

    // テーマ表示では枠の内側をつかむ。標準表示は従来の専用パネルを使う。
    private bool IsResizeEdge(int y) => _theme != OverlayTheme.Classic &&
        (_above ? y < GripHeight : y >= _body.Height - GripHeight);

    private void OnGripDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || (sender == _body && !IsResizeEdge(e.Y)))
        {
            return;
        }

        _dragging = true;
        _dragStartY = Cursor.Position.Y;
        _dragStartHeight = Height;
    }

    private void OnGripMove(object? sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            if (sender == _body)
                _body.Cursor = IsResizeEdge(e.Y) ? Cursors.SizeNS : Cursors.Default;
            return;
        }

        int shown = MemoLayout.DraggedHeight(_dragStartHeight, _dragStartY, Cursor.Position.Y, _above, ScaledMin);
        _height = MemoLayout.BaseHeight(shown, _scale, MinHeight);
        Reposition();
        _height = MemoLayout.BaseHeight(Height, _scale, MinHeight); // 画面に入らない分まで伸ばしたことにしない
    }

    private void OnGripUp(object? sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        HeightCommitted?.Invoke(this, _height);
    }

    // ---- ボタンの操作（オーバーレイのボタンから呼ばれる） ----

    /// <summary>オーバーレイのボタンを押した後も、続けて打てるようにメモ欄へ入力を戻す。</summary>
    private void FocusBox()
    {
        if (!Visible)
        {
            return;
        }

        Activate();
        _box.Focus();
    }

    private void Copy()
    {
        var (text, _, _) = MemoLayout.Target(_box.Text, _box.SelectionStart, _box.SelectionLength);
        if (SetClipboard(text))
        {
            _copiedMark = true; // コピーしたことが分かるように、少しの間だけ印を変える
            _copiedTimer.Stop();
            _copiedTimer.Start();
            PublishButtons();
        }

        FocusBox();
    }

    private void Cut()
    {
        var (text, start, length) = MemoLayout.Target(_box.Text, _box.SelectionStart, _box.SelectionLength);
        if (length > 0 && SetClipboard(text))
        {
            ApplyEdit(_box.Text.Remove(start, length), start);
        }

        FocusBox();
    }

    private void ClearAll()
    {
        if (_box.TextLength > 0 && (!ConfirmClear || AskClear()))
        {
            ApplyEdit("", 0);
        }

        FocusBox();
    }

    /// <summary>全消去の確認。既定のボタンは「いいえ」（Enter の押し間違いで消さない）。</summary>
    private bool AskClear() =>
        MessageBox.Show(this,
            "メモを全部消してよいか？\n（消した後も「元に戻す」で戻せる。この確認は右クリックメニューか settings.json の ConfirmMemoClear で無効にできる）",
            "ComfyUI Monitor", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
        == DialogResult.Yes;

    private void Undo()
    {
        if (_history.TryUndo(_current, out var s))
        {
            Restore(s);
        }

        FocusBox();
    }

    private void Redo()
    {
        if (_history.TryRedo(_current, out var s))
        {
            Restore(s);
        }

        FocusBox();
    }

    /// <summary>履歴の状態（文字と選択範囲）を入力欄に戻す。</summary>
    private void Restore(MemoState s)
    {
        SetTextSilently(s.Text);
        int start = Math.Clamp(s.SelectionStart, 0, s.Text.Length);
        _box.Select(start, Math.Clamp(s.SelectionLength, 0, s.Text.Length - start));
        _box.ScrollToCaret();
        AfterChange();
    }

    /// <summary>ボタンでの変更。前の状態を 1 件として積む。</summary>
    private void ApplyEdit(string text, int caret)
    {
        _history.PushAction(_current);
        SetTextSilently(text);
        _box.Select(Math.Clamp(caret, 0, text.Length), 0);
        AfterChange();
    }

    private void SetTextSilently(string text)
    {
        _suppress = true;
        try
        {
            _box.Text = text;
        }
        finally
        {
            _suppress = false;
        }
    }

    private static bool SetClipboard(string text)
    {
        if (text.Length == 0)
        {
            return false; // 空の文字列は Clipboard.SetText が受け付けない
        }

        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException ex)
        {
            AppLog.Write($"memo: クリップボードに書けなかった（{ex.Message}）");
            return false;
        }
    }

    // ---- 入力欄の右クリックメニュー ----

    /// <summary>
    /// TextBox 標準の編集メニューの代わり。標準の「元に戻す」は TextBox 自身の履歴（1 回分）を使うので、
    /// ボタンでの変更を戻せず、やり直しも無い。
    /// </summary>
    private ContextMenuStrip BuildEditMenu()
    {
        var undo = new ToolStripMenuItem("元に戻す(&U)", null, (_, _) => Undo()) { ShortcutKeyDisplayString = "Ctrl+Z" };
        var redo = new ToolStripMenuItem("やり直し(&R)", null, (_, _) => Redo()) { ShortcutKeyDisplayString = "Ctrl+Y" };
        var cut = new ToolStripMenuItem("切り取り(&T)", null, (_, _) => _box.Cut()) { ShortcutKeyDisplayString = "Ctrl+X" };
        var copy = new ToolStripMenuItem("コピー(&C)", null, (_, _) => _box.Copy()) { ShortcutKeyDisplayString = "Ctrl+C" };
        var paste = new ToolStripMenuItem("貼り付け(&P)", null, (_, _) => _box.Paste()) { ShortcutKeyDisplayString = "Ctrl+V" };
        var delete = new ToolStripMenuItem("削除(&D)", null, (_, _) => _box.DeleteSelection());
        var all = new ToolStripMenuItem("すべて選択(&A)", null, (_, _) => _box.SelectAll()) { ShortcutKeyDisplayString = "Ctrl+A" };

        var menu = new ContextMenuStrip();
        menu.Items.AddRange([undo, redo, new ToolStripSeparator(), cut, copy, paste, delete, new ToolStripSeparator(), all]);
        menu.Opening += (_, _) =>
        {
            bool selected = _box.SelectionLength > 0;
            undo.Enabled = _history.Count > 0;
            redo.Enabled = _history.CanRedo;
            cut.Enabled = copy.Enabled = delete.Enabled = selected;
            all.Enabled = _box.TextLength > 0;
        };
        return menu;
    }

    // ---- 入力 ----

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && (e.KeyCode == Keys.Y || (e.Shift && e.KeyCode == Keys.Z)))
        {
            Redo();
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.Z)
        {
            Undo(); // TextBox 自身の元に戻すは 1 回分しか無いので、こちらの履歴を使う
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.A)
        {
            _box.SelectAll(); // 複数行の TextBox は Ctrl+A で全選択しない
            e.SuppressKeyPress = true;
        }
        else if ((e.Control && e.KeyCode is Keys.V or Keys.X) || (e.Shift && e.KeyCode is Keys.Insert or Keys.Delete))
        {
            _nextIsAction = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnTextChanged()
    {
        if (_suppress)
        {
            return;
        }

        if (_nextIsAction || _box.InEditCommand)
        {
            _history.PushAction(_current);
        }
        else
        {
            _history.PushTyping(_current, _clock.ElapsedMilliseconds);
        }

        _nextIsAction = false;
        AfterChange();
    }

    private void AfterChange()
    {
        _current = Snapshot();
        PublishButtons();
        UpdateScrollBar();
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start(); // 入力が 1 秒止まったら保存する
    }

    private MemoState Snapshot() => new(_box.Text, _box.SelectionStart, _box.SelectionLength);

    private void Save()
    {
        _saveTimer.Stop();
        if (_dirty)
        {
            _dirty = false;
            MemoStore.Save(_box.Text);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !_closing)
        {
            e.Cancel = true; // Alt+F4 では閉じずに隠す（作り直すと履歴が消える）
            Hide();
            return;
        }

        Save();
        base.OnFormClosing(e);
    }

    /// <summary>アプリの終了時に呼ぶ。書きかけの内容を保存してから閉じる。</summary>
    public void CloseForExit()
    {
        _closing = true;
        Save();
        Hide(); // オーバーレイのボタンと、ボタン用に足した行を先に片付ける（位置を元に戻して保存する）
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _saveTimer.Dispose();
            _copiedTimer.Dispose();
            _textFont.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// メモ欄の入力欄。標準のスクロールバーを出さないので、行の数・先頭の行・スクロールを外から扱えるようにする。
/// ホイールは自前で行送りする（スクロールバーの無い入力欄がホイールで動くかに頼らない）。
/// </summary>
internal sealed class MemoTextBox : TextBox
{
    private const int EM_GETFIRSTVISIBLELINE = 0x00CE;
    private const int EM_GETLINECOUNT = 0x00BA;
    private const int EM_LINESCROLL = 0x00B6;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_PAINT = 0x000F;
    private const int EM_UNDO = 0x00C7;
    private const int WM_CUT = 0x0300;
    private const int WM_PASTE = 0x0302;
    private const int WM_CLEAR = 0x0303;
    private const int WM_UNDO = 0x0304;

    private int _lastFirst = -1;
    private int _wheelRemainder;

    /// <summary>見えている範囲が変わったかもしれない（描き直した・スクロールした）。</summary>
    public event EventHandler? ViewChanged;

    /// <summary>TextBox 自身の「元に戻す」が呼ばれた（Alt+BackSpace など）。TextBox の履歴は使わず、受け取る側が戻す。</summary>
    public event EventHandler? UndoRequested;

    /// <summary>切り取り・貼り付け・削除の途中か。この間の TextChanged は、続けた入力とまとめない。</summary>
    public bool InEditCommand { get; private set; }

    public void DeleteSelection() => SendMessage(Handle, WM_CLEAR, IntPtr.Zero, IntPtr.Zero);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public int FirstVisibleLine => IsHandleCreated ? (int)SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero) : 0;

    public int LineCount => IsHandleCreated ? Math.Max(1, (int)SendMessage(Handle, EM_GETLINECOUNT, IntPtr.Zero, IntPtr.Zero)) : 1;

    public int LineHeight => Font.Height;

    public void ScrollLines(int delta)
    {
        if (delta != 0 && IsHandleCreated)
        {
            SendMessage(Handle, EM_LINESCROLL, IntPtr.Zero, delta);
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEWHEEL)
        {
            int delta = (short)((long)m.WParam >> 16 & 0xFFFF);
            int lines = SystemInformation.MouseWheelScrollLines;
            _wheelRemainder += delta;
            int notches = _wheelRemainder / 120;
            _wheelRemainder -= notches * 120;
            ScrollLines(-notches * (lines > 0 ? lines : 3));
            return;
        }

        if (m.Msg is WM_UNDO or EM_UNDO)
        {
            UndoRequested?.Invoke(this, EventArgs.Empty);
            m.Result = 1;
            return;
        }

        if (m.Msg is WM_CUT or WM_PASTE or WM_CLEAR)
        {
            InEditCommand = true;
            try
            {
                base.WndProc(ref m);
            }
            finally
            {
                InEditCommand = false;
            }

            return;
        }

        base.WndProc(ref m);
        if (m.Msg == WM_PAINT)
        {
            // カーソル移動・入力で入力欄が自分でスクロールしたときも、描き直しの後に先頭の行が変わる
            int first = FirstVisibleLine;
            if (first != _lastFirst)
            {
                _lastFirst = first;
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}

/// <summary>
/// オーバーレイに合わせた細いスクロールバー。下地はメモ欄と同じ色（浮いて見えない）で、つまみだけ描く。
/// つかんで動かすと、その位置（y）を Scrolled で知らせる。全部の行が見えているときは何も描かない。
/// </summary>
internal sealed class MemoScrollBar : Control
{
    private (int Top, int Height)? _thumb;
    private bool _dragging;

    public event EventHandler<int>? Scrolled;

    public MemoScrollBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Default;
    }

    public void SetThumb((int Top, int Height)? thumb)
    {
        if (thumb != _thumb)
        {
            _thumb = thumb;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (_thumb is (int top, int height))
        {
            using var brush = new SolidBrush(ForeColor);
            e.Graphics.FillRectangle(brush, 0, top, Width, height);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && _thumb is not null)
        {
            _dragging = true;
            Scrolled?.Invoke(this, e.Y);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Scrolled?.Invoke(this, e.Y);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }
}

/// <summary>メモの内容の保存先（%APPDATA%\ComfyMonitor\memo.txt）。settings.json に入れないのは、入力のたびに設定の再読み込みが走らないようにするため。</summary>
internal static class MemoStore
{
    public static string FilePath => Path.Combine(AppSettings.Directory, "memo.txt");

    public static string Load()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        }
        catch (Exception ex)
        {
            AppLog.Write($"memo: 読めなかった（{ex.Message}）");
            return "";
        }
    }

    /// <summary>書きかけで落ちても前の内容が壊れないよう、一時ファイルに書いてから置き換える。</summary>
    public static void Save(string text)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Directory);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Write($"memo: 保存できなかった（{ex.Message}）");
        }
    }
}
