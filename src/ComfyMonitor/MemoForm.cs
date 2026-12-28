using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// オーバーレイのボタン 1 つ分（メモ欄の操作）。Click は UI スレッドで呼ぶ。
/// 同じ内容なら等しくなるよう、Click には毎回同じデリゲートを渡す（作り直すと再描画が増える）。
/// </summary>
internal sealed record MemoButton(string Glyph, string Tip, bool Enabled, Action Click, bool Active = false);

/// <summary>
/// オーバーレイのトリプルクリックで出すメモ欄（Issue #15）。オーバーレイの上か下に付けて出し、幅はオーバーレイと同じ。
/// オーバーレイから遠い側の縁をドラッグすると高さだけ変わる。入力欄は全面を文字に使う。
/// 操作のボタン（全消去・元に戻す・コピー・カット）はメモ欄の中ではなく、メモ欄に接するオーバーレイの行の右端に出す
/// （<see cref="OverlayForm.SetMemoButtons"/>）。
/// 透過：オーバーレイと同じ透過度を窓全体にかける（Form.Opacity）。子のコントロールを置く窓はピクセルごとのα値を持てないので、
/// 文字も同じだけ透ける。読めなくならないよう <see cref="MinOpacity"/> より薄くはしない。
/// スクロールバーは Windows 標準の白いものが浮くので出さず、細いバーを自前で描く。
/// 内容は %APPDATA%\ComfyMonitor\memos.json に保存し、次に起動したときも残す。高さは settings.json の MemoHeight。
/// </summary>
internal sealed class MemoForm : Form
{
    public const int MinHeight = 60; // 倍率 1 のときの高さの下限（MemoHeight も倍率 1 の値で持つ）
    internal const float BaseFontSize = 10f; // 倍率 1 のときの本文・タブの文字サイズ
    internal const string TextFontFamily = "Yu Gothic UI";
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
    private MemoEditorHost? _editor;
    private readonly bool _useLivePreview;
    private bool _editorReady, _editorFailed, _editorActive;
    private double _editorScroll;
    private int _editorAnchor, _editorHead;
    private readonly SemaphoreSlim _editorGate = new(1, 1);
    private readonly Panel _grip;
    private readonly Panel _body;
    private readonly MemoScrollBar _scroll;
    private Font _textFont = new(TextFontFamily, BaseFontSize);
    private double _scale = 1.0; // オーバーレイの拡大率（Ctrl+ホイール）。文字・高さ・縁の太さに掛ける
    private readonly Action _cutAction;
    private readonly Action _copyAction;
    private readonly Action _undoAction;
    private readonly Action _clearAction;
    private readonly Action _markdownAction;
    private bool _markdown;
    public event EventHandler<bool>? MarkdownChanged;
    private bool _copiedMark; // コピーした直後、少しの間だけコピーのボタンを印に変える

    private readonly MemoTabs _tabs;
    private readonly string _memoDirectory;
    private readonly Stack<(MemoTab Tab, int Index)> _closedTabs = new();
    private ContextMenuStrip? _tabMenu;
    internal ContextMenuStrip? TabMenu => _tabMenu;
    private MemoTab ActiveTab => _tabs.Tabs[_tabs.Selected];
    private MemoHistory _history => ActiveTab.History;
    private readonly MemoTabBar _tabStrip;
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

    public MemoForm(OverlayForm anchor, int height, double opacity, double scale, bool legacyMarkdown = false, string? memoDirectory = null, bool useLivePreview = true)
    {
        _anchor = anchor;
        _useLivePreview = useLivePreview;
        _memoDirectory = memoDirectory ?? AppSettings.Directory;
        _tabs = MemoTabs.Load(_memoDirectory, legacyMarkdown);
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
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.None, // 細いバー（_scroll）を自前で出す
            BorderStyle = BorderStyle.None,
            BackColor = Back,
            ForeColor = Color.Gainsboro,
            Font = _textFont,
            BaseFontSizePoints = BaseFontPt,
            MaxLength = 1_000_000,
        };
        _box.TextChanged += (_, _) => OnTextChanged();
        _box.KeyDown += OnBoxKeyDown;
        _box.ViewChanged += (_, _) => UpdateScrollBar();
        _box.UndoRequested += (_, _) => Undo();
        _box.ImeCompositionEnded += (_, _) =>
        {
            if (_editorReady && !_editorActive && _markdown && Visible)
                BeginInvoke((Action)(() => RunTransition(() => { })));
        };
        _box.CheckboxClicked += (_, span) =>
        {
            if (MemoMarkdown.TryToggleCheckbox(_box.Text, span, out string updated))
            {
                _current = Snapshot();
                int selectionStart = _box.SelectionStart, selectionLength = _box.SelectionLength;
                ApplyEdit(updated, selectionStart, selectionLength);
            }
        };
        _box.ContextMenuStrip = BuildEditMenu();

        _scroll = new MemoScrollBar { Width = ScrollBarWidth, BackColor = Back };
        _scroll.Scrolled += (_, y) => ScrollTo(y);

        _grip = new Panel { Height = GripHeight, BackColor = GripColor, Cursor = Cursors.SizeNS };
        _grip.MouseDown += OnGripDown;
        _grip.MouseMove += OnGripMove;
        _grip.MouseUp += OnGripUp;

        _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 4, 2, 4), BackColor = Back };
        _tabStrip = new MemoTabBar();
        _tabStrip.AddRequested += () => RunTransition(AddTab);
        _tabStrip.SelectRequested += index => WithTab(index, SelectTab);
        _tabStrip.RenameRequested += RenameTab;
        _tabStrip.RenameCommitted += (index, name) =>
        {
            if (index < 0 || index >= _tabs.Tabs.Count || string.IsNullOrWhiteSpace(name)) return;
            _tabs.Tabs[index].Name = name.Trim();
            RebuildTabs();
            MarkDirty();
        };
        _tabStrip.ReorderRequested += ReorderTab;
        _tabStrip.DeleteRequested += index => WithTab(index, DeleteTab);
        _tabStrip.MenuRequested += (index, point) =>
        {
            var menu = new ContextMenuStrip();
            _tabMenu = menu;
            menu.Items.Add("名前を変更", null, (_, _) => BeginInvoke((Action)(() => RenameTab(index))));
            var delete = menu.Items.Add("削除", null, (_, _) => WithTab(index, DeleteTab));
            delete.Enabled = _tabs.Tabs.Count > 1;
            var restore = menu.Items.Add("閉じたタブを復元", null, (_, _) => BeginInvoke((Action)(() => RunTransition(RestoreClosedTab))));
            restore.Enabled = _closedTabs.Count > 0;
            _anchor.CompanionUiOpen = true;
            menu.Closed += (_, _) => { _tabMenu = null; _anchor.CompanionUiOpen = false; BeginInvoke((Action)menu.Dispose); };
            menu.Show(_tabStrip, point);
        };
        _body.Controls.Add(_tabStrip);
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

        _cutAction = () => RunTransition(Cut);
        _copyAction = () => RunTransition(Copy);
        _undoAction = () => RunTransition(Undo);
        _clearAction = () => RunTransition(ClearAll);
        _markdownAction = () => RunTransition(ToggleMarkdown);

        _saveTimer.Tick += (_, _) => Save();
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copiedMark = false;
            PublishButtons();
        };

        _suppress = true;
        _box.Text = ActiveTab.Text;
        _suppress = false;
        _current = Snapshot();
        SetMarkdown(ActiveTab.Markdown);
        RebuildTabs();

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
        RunTransition(() => { });
        FocusBox();
        if (!_editorActive) { _box.Select(_box.TextLength, 0); _box.ScrollToCaret(); }
        else _editor?.FocusEditor();
    }

    private int ScaledMin => MemoLayout.ScaledHeight(MinHeight, _scale);

    private int GripHeight => Math.Max(4, (int)Math.Round(GripSize * _scale));

    private float BaseFontPt => (float)(BaseFontSize * _scale);

    private Font MakeFont(double scale) => new(TextFontFamily, (float)(BaseFontSize * scale * Math.Max(96, DeviceDpi) / 96.0));

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _box.BaseFontSizePoints = BaseFontPt;
        _box.RefreshMarkdownStyle();
        Reposition();
        LayoutBody();
        RebuildTabs();
    }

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
        _box.BaseFontSizePoints = BaseFontPt;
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
        _tabStrip.BackColor = _body.BackColor;
        _box.ForeColor = classic ? Color.Gainsboro : Color.White;
        _grip.Visible = classic;
        _body.Cursor = Cursors.Default;
        _scroll.ForeColor = classic ? Color.FromArgb(95, 95, 108) : accent;
        _body.Padding = classic ? new Padding(6, 4, 2, 4) : new Padding(FramePad);
        LayoutBody();
        UpdateFrameRegion();
        _body.Invalidate(true);
        _box.RefreshMarkdownStyle();
        RebuildTabs();
        UpdateEditorTheme();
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
            new MemoButton("MD", _markdown ? "Markdown: ON" : "Markdown: OFF", true, _markdownAction, _markdown),
        ], _above);
    }

    // ---- 入力欄とスクロールバーの配置 ----

    private async void RunTransition(Action action)
    {
        await _editorGate.WaitAsync();
        try
        {
            if (_closing || IsDisposed) return;
            bool wasActive = _editorActive;
            if (wasActive && _editor is not null) await _editor.FlushAsync();
            if (_closing || IsDisposed) return;
            var previousTab = ActiveTab;
            bool previousMarkdown = _markdown;
            var previousState = Snapshot();
            action();
            bool changedEditor = !ReferenceEquals(previousTab, ActiveTab) || previousMarkdown != _markdown;
            if (changedEditor || !wasActive || !_editorActive)
                SwitchEditor();
            else if (_editor is not null)
            {
                var current = Snapshot();
                if (current != previousState)
                {
                    int start = current.SelectionStart;
                    _editorAnchor = start; _editorHead = start + current.SelectionLength;
                    _editor.Restore(NormalizeEditorText(current.Text), _editorAnchor, _editorHead, _editorScroll);
                }
                else _editor.Resume();
                if (Visible) _editor.FocusEditor();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"memo editor transition: {ex.Message}");
            _editor?.ReportFailure(ex.Message);
        }
        finally { _editorGate.Release(); }
    }

    private void WithTab(int index, Action<int> action)
    {
        if (index < 0 || index >= _tabs.Tabs.Count) return;
        var tab = _tabs.Tabs[index];
        RunTransition(() => { int current = _tabs.Tabs.IndexOf(tab); if (current >= 0) action(current); });
    }

    private void SwitchEditor()
    {
        if (!_markdown || _editorFailed || !_useLivePreview)
        {
            bool returnFocus = _editorActive;
            _editorActive = false;
            if (_editor is not null) _editor.Control.Visible = false;
            _box.Visible = _scroll.Visible = true;
            if (returnFocus && Visible) _box.Focus();
            return;
        }
        if (_editor is null)
        {
            _editor = new MemoEditorHost();
            _body.Controls.Add(_editor.Control);
            _editor.StateChanged += OnEditorState;
            _editor.ContextMenu += ShowEditorMenu;
            _editor.Command += HandleEditorCommand;
            _editor.Failed += reason =>
            {
                AppLog.Write($"memo editor: {reason}");
                _editorFailed = true; _editorActive = false;
                _editor.Control.Visible = false;
                _box.Visible = _scroll.Visible = true;
                _box.SetMarkdown(_markdown);
                if (Visible && !_closing && IsHandleCreated)
                    BeginInvoke((Action)(() => MessageBox.Show(this, $"Markdown エディターを使用できないため、従来の入力欄に切り替えた。\n理由: {reason}", "ComfyMonitor", MessageBoxButtons.OK, MessageBoxIcon.Warning)));
            };
            LayoutBody();
            _ = InitializeEditorAsync(_editor);
            return;
        }
        if (!_editorReady || IsDisposed || _box.IsImeComposing) return;
        _editorActive = true;
        _box.SetMarkdown(false);
        _box.Visible = _scroll.Visible = false;
        _editor.Control.Visible = true;
        _editor.Control.BringToFront();
        UpdateEditorTheme();
        LoadEditor();
        if (Visible) _editor.FocusEditor();
    }

    private void HandleEditorCommand(string command)
    {
        switch (command)
        {
            case "hide": Hide(); break;
            case "undo": RunTransition(Undo); break;
            case "redo": RunTransition(Redo); break;
            case "rename-tab": RenameTab(_tabs.Selected); break;
            case "restore-tab": RunTransition(RestoreClosedTab); break;
        }
    }

    private async Task InitializeEditorAsync(MemoEditorHost editor)
    {
        bool ready = await editor.InitializeAsync();
        await _editorGate.WaitAsync();
        try
        {
            if (_closing || IsDisposed || !ReferenceEquals(editor, _editor)) return;
            _editorReady = ready;
            if (ready && _markdown && Visible) SwitchEditor();
        }
        finally { _editorGate.Release(); }
    }

    private void UpdateEditorTheme()
    {
        if (!_editorReady || _editor is null) return;
        Color accent = _theme == OverlayTheme.Cyberpunk ? Color.DeepPink : Color.Turquoise;
        _editor.Theme(_box.ForeColor, _box.BackColor, accent, BaseFontPt * 96.0 / 72.0);
    }

    private void LoadEditor()
    {
        if (!_editorActive || _editor is null) return;
        int start = _box.SelectionStart;
        if (Math.Min(_editorAnchor, _editorHead) != start || Math.Abs(_editorHead - _editorAnchor) != _box.SelectionLength)
        { _editorAnchor = start; _editorHead = start + _box.SelectionLength; }
        _editor.Load(NormalizeEditorText(_box.Text), _editorAnchor, _editorHead, _editorScroll);
    }

    internal static string NormalizeEditorText(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private void OnEditorState(string text, int anchor, int head, double scroll, string kind)
    {
        if (!_editorActive) return;
        var before = _current;
        bool changed = text != NormalizeEditorText(before.Text);
        if (changed)
        {
            if (kind == "typing") _history.PushTyping(before, _clock.ElapsedMilliseconds);
            else _history.PushAction(before);
        }
        _editorAnchor = anchor; _editorHead = head; _editorScroll = scroll;
        if (changed) SetTextSilently(text);
        _box.Select(Math.Min(anchor, head), Math.Abs(head - anchor));
        _current = Snapshot();
        if (changed)
        {
            ActiveTab.Text = text;
            MarkDirty();
            PublishButtons();
        }
    }

    public void SetMarkdown(bool enabled)
    {
        if (_markdown == enabled) return;
        _markdown = enabled;
        _box.SetMarkdown(enabled && !_editorActive);
        PublishButtons();
    }

    private void ToggleMarkdown()
    {
        SetMarkdown(!_markdown);
        ActiveTab.Markdown = _markdown;
        MarkDirty();
        MarkdownChanged?.Invoke(this, _markdown);
        FocusBox();
    }

    private void RebuildTabs()
    {
        _tabStrip.ForeColor = _box.ForeColor;
        _tabStrip.UpdateTabs(_tabs.Tabs.Select(t => t.Name).ToArray(), _tabs.Selected, _theme, _scale, DeviceDpi);
    }

    private void SelectTab(int index)
    {
        if (index == _tabs.Selected || index < 0 || index >= _tabs.Tabs.Count) return;
        if (!_editorActive) ActiveTab.Text = _box.Text;
        ActiveTab.State = Snapshot();
        ActiveTab.Scroll = _box.GetScrollPosition();
        ActiveTab.EditorScroll = _editorScroll; ActiveTab.EditorAnchor = _editorAnchor; ActiveTab.EditorHead = _editorHead;
        _tabs.Selected = index;
        var tab = ActiveTab;
        _editorScroll = tab.EditorScroll; _editorAnchor = tab.EditorAnchor; _editorHead = tab.EditorHead;
        SetTextSilently(tab.Text);
        int start = Math.Clamp(tab.State.SelectionStart, 0, tab.Text.Length);
        _box.Select(start, Math.Clamp(tab.State.SelectionLength, 0, tab.Text.Length - start));
        _current = Snapshot();
        SetMarkdown(tab.Markdown);
        _box.SetScrollPosition(tab.Scroll);
        UpdateScrollBar();
        RebuildTabs();
        MarkDirty();
        FocusBox();
    }

    private void AddTab()
    {
        _tabs.Tabs.Add(new MemoTab { Name = $"メモ {_tabs.Tabs.Count + 1}" });
        SelectTab(_tabs.Tabs.Count - 1);
    }

    private void DeleteTab(int index)
    {
        if (_tabs.Tabs.Count <= 1 || index < 0 || index >= _tabs.Tabs.Count) return;
        var tab = _tabs.Tabs[index];
        if (index == _tabs.Selected) { if (!_editorActive) tab.Text = _box.Text; tab.State = Snapshot(); tab.Scroll = _box.GetScrollPosition(); }
        if (tab.Text.Length > 0 && !ConfirmTabDelete(tab.Name)) return;
        if (index == _tabs.Selected) SelectTab(index == 0 ? 1 : index - 1);
        _closedTabs.Push((tab, index));
        _tabs.Tabs.RemoveAt(index);
        if (index < _tabs.Selected) _tabs.Selected--;
        RebuildTabs();
        MarkDirty();
    }

    private void RestoreClosedTab()
    {
        if (!_closedTabs.TryPop(out var closed)) return;
        int index = Math.Clamp(closed.Index, 0, _tabs.Tabs.Count);
        _tabs.Tabs.Insert(index, closed.Tab);
        if (_tabs.Selected >= index) _tabs.Selected++;
        SelectTab(index);
    }

    private DialogResult ShowCompanionDialog(Form dialog)
    {
        dialog.TopMost = true;
        _anchor.CompanionUiOpen = true;
        try { return dialog.ShowDialog(this); }
        finally { _anchor.CompanionUiOpen = false; }
    }

    private bool ConfirmTabDelete(string name)
    {
        using var dialog = new Form { Text = "タブの削除", StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(360, 115) };
        using var label = new Label { Left = 12, Top = 12, Width = 335, Height = 48, Text = $"「{name}」を閉じる？\n閉じたタブは Ctrl+Shift+T で復元できる。" };
        using var ok = new Button { Text = "削除", DialogResult = DialogResult.OK, Left = 190, Top = 75, Width = 75 };
        using var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Left = 275, Top = 75, Width = 75 };
        dialog.Controls.AddRange([label, ok, cancel]); dialog.AcceptButton = cancel; dialog.CancelButton = cancel;
        return ShowCompanionDialog(dialog) == DialogResult.OK;
    }

    private void RenameTab(int index)
    {
        if (index < 0 || index >= _tabs.Tabs.Count) return;
        SelectTab(index);
        _tabStrip.BeginRename(index);
    }

    private void ReorderTab(int from, int to)
    {
        if (from < 0 || from >= _tabs.Tabs.Count || to < 0 || to >= _tabs.Tabs.Count || from == to) return;
        var selected = ActiveTab;
        var tab = _tabs.Tabs[from];
        _tabs.Tabs.RemoveAt(from);
        _tabs.Tabs.Insert(to, tab);
        _tabs.Selected = _tabs.Tabs.IndexOf(selected);
        RebuildTabs();
        MarkDirty();
    }

    private void LayoutBody()
    {
        var p = _body.Padding;
        int w = _body.ClientSize.Width - p.Horizontal - ScrollBarWidth - ScrollBarGap;
        int tabHeight = Math.Max(1, (int)Math.Round(23 * _scale * DeviceDpi / 96.0));
        int h = _body.ClientSize.Height - p.Vertical - tabHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        _tabStrip.Bounds = new Rectangle(p.Left, p.Top, Math.Max(0, _body.ClientSize.Width - p.Horizontal), tabHeight);
        var box = new Rectangle(p.Left, p.Top + tabHeight, w, h);
        if (_box.Bounds != box)
        {
            _box.Bounds = box;
        }

        if (_editor is not null) _editor.Control.Bounds = new Rectangle(box.Left, box.Top, box.Width + ScrollBarGap + ScrollBarWidth, box.Height);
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
        if (_editorActive) _editor?.FocusEditor(); else _box.Focus();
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
        _box.PreserveScroll(() =>
        {
            SetTextSilently(s.Text);
            int start = Math.Clamp(s.SelectionStart, 0, s.Text.Length);
            _box.Select(start, Math.Clamp(s.SelectionLength, 0, s.Text.Length - start));
        });
        AfterChange();
    }

    /// <summary>ボタンでの変更。前の状態を 1 件として積む。</summary>
    private void ApplyEdit(string text, int caret, int selectionLength = 0)
    {
        _history.PushAction(_current);
        _box.PreserveScroll(() =>
        {
            SetTextSilently(text);
            int start = Math.Clamp(caret, 0, text.Length);
            _box.Select(start, Math.Clamp(selectionLength, 0, text.Length - start));
        });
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
    private void ShowEditorMenu(Point point)
    {
        if (_editor is null || !_editorActive || IsDisposed || !Visible) return;
        try
        {
            var menu = _box.ContextMenuStrip;
            if (menu is null) return;
            _anchor.CompanionUiOpen = true;
            menu.Show(_editor.Control, point);
        }
        catch (Exception ex)
        {
            _anchor.CompanionUiOpen = false;
            AppLog.Write($"memo editor menu: {ex.Message}");
            _editor.ReportFailure(ex.Message);
        }
    }

    private void SendEditorEdit(string command)
    {
        if (!_editorActive || _editor is null) return;
        _editor.Edit(command);
        if (Visible) _editor.FocusEditor();
    }

    private ContextMenuStrip BuildEditMenu()
    {
        var undo = new ToolStripMenuItem("元に戻す(&U)", null, (_, _) => RunTransition(() => Undo())) { ShortcutKeyDisplayString = "Ctrl+Z" };
        var redo = new ToolStripMenuItem("やり直し(&R)", null, (_, _) => RunTransition(() => Redo())) { ShortcutKeyDisplayString = "Ctrl+Y" };
        var cut = new ToolStripMenuItem("切り取り(&T)", null, (_, _) => { if (_editorActive) SendEditorEdit("cut"); else RunTransition(() => _box.Cut()); }) { ShortcutKeyDisplayString = "Ctrl+X" };
        var copy = new ToolStripMenuItem("コピー(&C)", null, (_, _) => { if (_editorActive) SendEditorEdit("copy"); else RunTransition(() => _box.Copy()); }) { ShortcutKeyDisplayString = "Ctrl+C" };
        var paste = new ToolStripMenuItem("貼り付け(&P)", null, (_, _) => RunTransition(() => _box.Paste())) { ShortcutKeyDisplayString = "Ctrl+V" };
        var delete = new ToolStripMenuItem("削除(&D)", null, (_, _) => RunTransition(() => _box.DeleteSelection()));
        var all = new ToolStripMenuItem("すべて選択(&A)", null, (_, _) => RunTransition(() => _box.SelectAll())) { ShortcutKeyDisplayString = "Ctrl+A" };

        var menu = new ContextMenuStrip();
        var table = new ToolStripMenuItem("表");
        foreach (var (label, command) in new (string, string)[]
        {
            ("表を挿入", "table-insert"), ("行を追加", "table-add-row"), ("行を削除", "table-delete-row"),
            ("行を上へ", "table-move-row-up"), ("行を下へ", "table-move-row-down"),
            ("列を追加", "table-add-column"), ("列を削除", "table-delete-column"),
            ("列を左へ", "table-move-column-left"), ("列を右へ", "table-move-column-right"),
            ("昇順で並べ替え", "table-sort-asc"), ("降順で並べ替え", "table-sort-desc"),
            ("列を左揃え", "table-align-left"), ("列を中央揃え", "table-align-center"), ("列を右揃え", "table-align-right")
        }) table.DropDownItems.Add(label, null, (_, _) => SendEditorEdit(command));
        menu.Items.AddRange([undo, redo, new ToolStripSeparator(), cut, copy, paste, delete, new ToolStripSeparator(), all, table]);
        menu.Closed += (_, _) => _anchor.CompanionUiOpen = false;
        menu.Opening += (_, _) =>
        {
            bool selected = _box.SelectionLength > 0;
            undo.Enabled = _history.Count > 0;
            redo.Enabled = _history.CanRedo;
            cut.Enabled = copy.Enabled = _editorActive ? _box.TextLength > 0 : selected;
            delete.Enabled = selected;
            table.Visible = _editorActive;
            all.Enabled = _box.TextLength > 0;
        };
        return menu;
    }

    // ---- 入力 ----

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_markdown && !_box.IsImeComposing && e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.B
            && MemoMarkdown.TryToggleBold(_box.Text, _box.SelectionStart, _box.SelectionLength, out string bold, out int boldStart, out int boldLength))
        {
            _current = Snapshot();
            ApplyEdit(bold, boldStart, boldLength);
            e.SuppressKeyPress = true;
        }
        else if (_markdown && !_box.IsImeComposing && !e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.Enter && _box.SelectionLength == 0
            && MemoMarkdown.TryContinueList(_box.Text, _box.SelectionStart, out string continued, out int caret))
        {
            _current = Snapshot();
            ApplyEdit(continued, caret);
            e.SuppressKeyPress = true;
        }
        else if (e.Control && (e.KeyCode == Keys.Y || (e.Shift && e.KeyCode == Keys.Z)))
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

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Shift | Keys.T)) { RunTransition(RestoreClosedTab); return true; }
        if (keyData == Keys.F2) { RenameTab(_tabs.Selected); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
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
        ActiveTab.Text = _box.Text;
        MarkDirty();
    }

    private void MarkDirty()
    {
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
            try { _tabs.Save(_memoDirectory); _dirty = false; }
            catch (Exception ex) { AppLog.Write($"memo: 保存できなかった（{ex.Message}）"); }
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
        Hide();
        Close();
    }

    public async Task CloseForExitAsync()
    {
        _closing = true;
        await _editorGate.WaitAsync();
        try { if (_editorActive && _editor is not null) await _editor.FlushAsync(); }
        finally { _editorGate.Release(); }
        Save();
        Hide(); // オーバーレイのボタンと、ボタン用に足した行を先に片付ける（位置を元に戻して保存する）
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _editor?.Dispose();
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
internal sealed class MemoTextBox : RichTextBox
{
    private const int EM_GETFIRSTVISIBLELINE = 0x00CE;
    private const int EM_GETLINECOUNT = 0x00BA;
    private const int EM_LINESCROLL = 0x00B6;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_PAINT = 0x000F;
    private const int EM_UNDO = 0x00C7;
    private const int WM_CUT = 0x0300;
    private const int WM_COPY = 0x0301;
    private const int WM_PASTE = 0x0302;
    private const int WM_CLEAR = 0x0303;
    private const int WM_UNDO = 0x0304;

    private bool _markdown;
    private bool _formatting;
    private bool _formatPending;
    private bool _imeComposing;
    private bool _selecting;
    private bool _formatDeferred;
    private bool _shiftSelecting;
    private bool _selectionReversed;
    private int _dragAnchor;
    private int _previousStart, _previousEnd;
    private (int Start, int End)? _formattedLines;
    private (int Start, int End)? _compositionLines;
    internal bool IsImeComposing => _imeComposing;
    private List<MarkdownSpan> _markdownSpans = [];
    private string? _formattedText;
    public MemoTextBox() => AutoWordSelection = false;
    public event EventHandler<MarkdownSpan>? CheckboxClicked;
    internal event EventHandler? ImeCompositionEnded;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<string> WriteClipboard { get; set; } = Clipboard.SetText;

    /// <summary>
    /// EM_SETCHARFORMAT に渡す基準フォントサイズ（pt）。
    /// RichTextBox の SelectionFont は twips（pt × 20）で指定され RichEdit 側が DPI を掛けて描くため、
    /// WinForms が OnDpiChanged で拡大済みの Font.Size を渡すと DPI が二重適用される（125% モニターで 1.56 倍）。
    /// 未設定（0 以下）の場合は Font.Size を使う。
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal float BaseFontSizePoints { get; set; }

    private float EffectiveBaseFontSize => BaseFontSizePoints > 0 ? BaseFontSizePoints : Font.Size;

    internal static RectangleF CheckboxBounds(Point position, int fontHeight, int lineHeight = 0, int bodyX = -1)
    {
        float size = Math.Max(7f, fontHeight * 0.45f);
        int h = lineHeight > 0 ? lineHeight : (int)Math.Round(fontHeight * 1.25f);
        float mid = position.Y + h * 0.52f;
        float x = position.X + 2f;
        if (bodyX > position.X)
        {
            float available = bodyX - position.X;
            float rightGap = Math.Max(2f, fontHeight * 0.16f);
            if (available >= size + rightGap)
                x = Math.Max(position.X + 1f, position.X + Math.Min(2f, (available - size - rightGap) / 2f));
            else if (available >= size)
                x = position.X + Math.Max(1f, (available - size) / 2f);
        }
        return new RectangleF(x, mid - size / 2f, size, size);
    }

    internal static int CheckboxMarkerStart(string source, MarkdownSpan span)
    {
        if (span.Start < 0 || span.Length <= 0 || span.Start > source.Length - span.Length) return span.Start;
        int bracket = source.IndexOf('[', span.Start, span.Length);
        return bracket >= 0 ? bracket : span.Start;
    }

    private int GetVisualLineHeight(int charIndex)
    {
        if (!IsHandleCreated) return (int)Math.Round(Font.Height * 1.25f);
        int line = GetLineFromCharIndex(charIndex);
        int lines = LineCount;
        int maxReasonable = Math.Max(Font.Height * 2, (int)Math.Round(Font.Height * 2.5f));
        if (line + 1 < lines)
        {
            int curStart = GetFirstCharIndexFromLine(line);
            int nextStart = GetFirstCharIndexFromLine(line + 1);
            int dy = GetPositionFromCharIndex(nextStart).Y - GetPositionFromCharIndex(curStart).Y;
            if (dy > 0 && dy <= maxReasonable) return dy;
        }
        if (line > 0)
        {
            int prevStart = GetFirstCharIndexFromLine(line - 1);
            int curStart = GetFirstCharIndexFromLine(line);
            int dy = GetPositionFromCharIndex(curStart).Y - GetPositionFromCharIndex(prevStart).Y;
            if (dy > 0 && dy <= maxReasonable) return dy;
        }
        return Math.Max(Font.Height, (int)Math.Round(Font.Height * 1.25f));
    }

    private RectangleF CheckboxBoundsForSpan(string source, MarkdownSpan span)
    {
        int markerStart = CheckboxMarkerStart(source, span);
        Point p = GetPositionFromCharIndex(markerStart);
        int bodyIndex = Math.Min(source.Length, span.Start + span.Length);
        int bodyX = bodyIndex > markerStart && bodyIndex <= source.Length ? GetPositionFromCharIndex(bodyIndex).X : -1;
        return CheckboxBounds(p, Font.Height, GetVisualLineHeight(span.Start), bodyX);
    }

    public void SetMarkdown(bool value)
    {
        _markdown = value;
        RefreshMarkdown();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // RichEdit のオプションも明示する（ハンドル再作成時を含む）。
        SendMessage(Handle, 0x044D, (IntPtr)3, (IntPtr)unchecked((int)~0x00000001)); // EM_SETOPTIONS, ECOOP_AND, ~ECO_AUTOWORDSELECTION
        if (Math.Abs(ZoomFactor - 1f) > 0.001f) ZoomFactor = 1f;
        QueueMarkdown();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        if (_formatting) return;
        if (!_imeComposing)
        {
            _markdownSpans.Clear();
            _formattedText = null;
        }
        if (_markdown && IsHandleCreated) Invalidate();
        base.OnTextChanged(e);
        _formattedLines = null;
        QueueMarkdown();
    }

    protected override void OnSelectionChanged(EventArgs e)
    {
        base.OnSelectionChanged(e);
        if (_formatting) return;
        int start = SelectionStart, end = start + SelectionLength;
        if (SelectionLength == 0) _selectionReversed = false;
        else if (end == _previousEnd && start != _previousStart) _selectionReversed = true;
        else if (start == _previousStart && end != _previousEnd) _selectionReversed = false;
        _previousStart = start; _previousEnd = end;
        if (_formattedLines == ActiveLines(Text, start, SelectionLength)) return;
        QueueMarkdown();
    }

    internal static (int Start, int End) ActiveLines(string text, int start, int length)
    {
        start = Math.Clamp(start, 0, text.Length);
        int end = Math.Clamp(start + length, start, text.Length);
        int first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        int lastPosition = length == 0 ? end : Math.Max(start, end - 1);
        int last = text.IndexOf('\n', lastPosition);
        return (first, last < 0 ? text.Length : last);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Shift && e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown)
            _shiftSelecting = true;
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_shiftSelecting && (e.KeyCode is Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey || !e.Shift))
        {
            _shiftSelecting = false;
            if (_formatDeferred) { _formatDeferred = false; QueueMarkdown(); }
        }
    }

    private void QueueMarkdown()
    {
        if (_selecting || _shiftSelecting) { _formatDeferred = true; return; }
        if (!_markdown || _formatting || _formatPending || _imeComposing || !IsHandleCreated || IsDisposed) return;
        _formatPending = true;
        BeginInvoke((Action)(() => { _formatPending = false; if (_selecting || _shiftSelecting) _formatDeferred = true; else if (!IsDisposed && !_imeComposing) RefreshMarkdown(); }));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CharFormat
    {
        public uint Size, Mask, Effects;
        public int Height, Offset, TextColor;
        public byte CharacterSet, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
        public ushort Weight;
        public short Spacing;
        public uint BackColor, Locale, Reserved;
        public short Style;
        public ushort Kerning;
        public byte UnderlineType, Animation, RevisionAuthor, UnderlineColor;
    }

    private void SetHidden(bool hidden)
    {
        var cf = new CharFormat { Size = (uint)Marshal.SizeOf<CharFormat>(), Mask = 0x100, Effects = hidden ? 0x100u : 0u, FaceName = "" };
        SendFormat(Handle, 0x0444, 1, ref cf);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendFormat(IntPtr handle, int message, int selection, ref CharFormat format);

    public void RefreshMarkdownStyle() => RefreshMarkdown();

    private void RefreshMarkdown()
    {
        if (_selecting || _shiftSelecting || _imeComposing) { _formatDeferred = true; return; }
        if (!IsHandleCreated || _formatting) return;
        _formatDeferred = false;
        _formatting = true;
        int selectionStart = SelectionStart, selectionLength = SelectionLength;
        Point scroll = GetScrollPosition();
        SendMessage(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW
        try
        {
            if (Math.Abs(ZoomFactor - 1f) > 0.001f) ZoomFactor = 1f;
            float basePt = EffectiveBaseFontSize;
            using var baseFont = new Font(Font.FontFamily.Name, basePt, FontStyle.Regular);
            string source = Text;
            SelectAll();
            SetHidden(false);
            SelectionFont = baseFont;
            SelectionColor = ForeColor;
            SelectionBackColor = BackColor;
            _markdownSpans = _markdown ? MemoMarkdown.Parse(source, selectionStart, selectionLength) : [];
            _formattedText = source;
            _formattedLines = _markdown ? ActiveLines(source, selectionStart, selectionLength) : null;
            if (_markdown)
            {
                foreach (var span in _markdownSpans)
                {
                    if (span.Length <= 0) continue;
                    Select(span.Start, span.Length);
                    if ((span.Style & MarkdownStyle.Hidden) != 0) { SetHidden(true); continue; }
                    if ((span.Style & (MarkdownStyle.Bullet | MarkdownStyle.Checkbox | MarkdownStyle.Rule)) != 0)
                    {
                        if ((span.Style & MarkdownStyle.Checkbox) != 0)
                        {
                            // "- [ ] " などの先頭箇条書き記号は隠し、チェックボックス本体を本文と同じフォントサイズで幅だけ残す
                            string prefix = source.Substring(span.Start, span.Length);
                            int indent = prefix.Length - prefix.TrimStart(' ').Length;
                            int bracket = prefix.IndexOf('[');
                            if (bracket > indent)
                            {
                                Select(span.Start + indent, bracket - indent);
                                SetHidden(true);
                                Select(span.Start + bracket, span.Length - bracket);
                            }
                        }
                        SelectionFont = baseFont;
                        SelectionColor = BackColor; // 記号の幅を残して上からマーカーを描く
                        continue;
                    }
                    FontStyle style = FontStyle.Regular;
                    if ((span.Style & MarkdownStyle.Bold) != 0) style |= FontStyle.Bold;
                    if ((span.Style & MarkdownStyle.Italic) != 0) style |= FontStyle.Italic;
                    if ((span.Style & MarkdownStyle.Strike) != 0) style |= FontStyle.Strikeout;
                    using var font = new Font((span.Style & MarkdownStyle.Code) != 0 ? "Consolas" : Font.FontFamily.Name,
                        basePt * ((span.Style & MarkdownStyle.Heading) != 0 ? 1.2f : 1f), style);
                    SelectionFont = font;
                    if ((span.Style & MarkdownStyle.Code) != 0) SelectionBackColor = Color.FromArgb(60, 60, 65);
                    if ((span.Style & MarkdownStyle.Quote) != 0) SelectionColor = Color.Silver;
                    if ((span.Style & MarkdownStyle.Checked) != 0) SelectionColor = Color.FromArgb((ForeColor.R + BackColor.R) / 2, (ForeColor.G + BackColor.G) / 2, (ForeColor.B + BackColor.B) / 2);
                }
            }
            int selectionEnd = selectionStart + selectionLength;
            SendMessage(Handle, 0x00B1, (IntPtr)(_selectionReversed ? selectionEnd : selectionStart), (IntPtr)(_selectionReversed ? selectionStart : selectionEnd)); // EM_SETSEL: anchor, caret
            SetScrollPosition(scroll);
        }
        finally
        {
            SendMessage(Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
            Invalidate();
            _formatting = false;
        }
    }

    internal IEnumerable<MarkdownSpan> GetMarkdownMarkers(string source)
    {
        if (!_markdown || _formatting || _formattedText is not { } formattedText) yield break;

        int offset = 0;
        (int Start, int End)? changedLines = null;
        if (source != formattedText)
        {
            if (!_imeComposing || _compositionLines is not { } lines) yield break;

            // 変換対象行より前後の原文が一致する場合だけ、後続行の位置を補正する。
            offset = source.Length - formattedText.Length;
            if (lines.End + offset < lines.Start ||
                !source.AsSpan(0, lines.Start).SequenceEqual(formattedText.AsSpan(0, lines.Start)) ||
                !source.AsSpan(lines.End + offset).SequenceEqual(formattedText.AsSpan(lines.End))) yield break;

            changedLines = lines;
        }

        foreach (var span in _markdownSpans)
        {
            if ((span.Style & (MarkdownStyle.Bullet | MarkdownStyle.Checkbox | MarkdownStyle.Rule)) == 0) continue;
            if (changedLines is not { } changed || span.Start < changed.Start)
                yield return span;
            else if (span.Start > changed.End)
                yield return span with { Start = span.Start + offset };
        }
    }

    private void DrawMarkdownMarkers(Region updateRegion)
    {
        if (!_markdown || _formatting || _markdownSpans.Count == 0) return;
        string source = Text;
        using var g = Graphics.FromHwnd(Handle);
        g.SetClip(updateRegion, System.Drawing.Drawing2D.CombineMode.Intersect);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb((ForeColor.R + BackColor.R) / 2, (ForeColor.G + BackColor.G) / 2, (ForeColor.B + BackColor.B) / 2), Math.Max(1f, Font.Height / 14f));
        using var brush = new SolidBrush(pen.Color);
        foreach (var span in GetMarkdownMarkers(source))
        {
            Point p = GetPositionFromCharIndex(span.Start);
            if (p.Y < -Font.Height || p.Y >= ClientSize.Height) continue;
            int lineHeight = GetVisualLineHeight(span.Start);
            float mid = p.Y + lineHeight * 0.52f;
            if ((span.Style & MarkdownStyle.Rule) != 0)
                g.DrawLine(pen, Math.Max(2, p.X), mid, Math.Max(2, ClientSize.Width - 4), mid);
            else if ((span.Style & MarkdownStyle.Bullet) != 0)
            {
                float diameter = Math.Max(3f, Font.Height * 0.20f);
                g.FillEllipse(brush, p.X + 2, mid - diameter / 2, diameter, diameter);
            }
            else
            {
                var rect = CheckboxBoundsForSpan(source, span);
                float size = rect.Width;
                g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                if ((span.Style & MarkdownStyle.Checked) != 0)
                {
                    float cMid = rect.Y + rect.Height / 2f;
                    g.DrawLine(pen, rect.Left + size * .18f, cMid, rect.Left + size * .42f, rect.Bottom - size * .2f);
                    g.DrawLine(pen, rect.Left + size * .42f, rect.Bottom - size * .2f, rect.Right - size * .12f, rect.Top + size * .15f);
                }
            }
        }
    }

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

    [DllImport("user32.dll")]
    private static extern int GetUpdateRgn(IntPtr hWnd, IntPtr region, bool erase);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendPoint(IntPtr hWnd, int msg, IntPtr wParam, ref Point point);

    internal Point GetScrollPosition()
    {
        Point position = Point.Empty;
        if (IsHandleCreated) SendPoint(Handle, 0x04DD, IntPtr.Zero, ref position); // EM_GETSCROLLPOS
        return position;
    }

    internal void SetScrollPosition(Point position)
    {
        if (IsHandleCreated) SendPoint(Handle, 0x04DE, IntPtr.Zero, ref position); // EM_SETSCROLLPOS
    }

    internal void PreserveScroll(Action action)
    {
        if (!IsHandleCreated) { action(); return; }
        Point position = GetScrollPosition();
        SendMessage(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
        try { action(); }
        finally
        {
            SetScrollPosition(position);
            SendMessage(Handle, 0x000B, (IntPtr)1, IntPtr.Zero);
            Invalidate();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public int FirstVisibleLine => IsHandleCreated ? (int)SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero) : 0;

    public int LineCount => IsHandleCreated ? Math.Max(1, (int)SendMessage(Handle, EM_GETLINECOUNT, IntPtr.Zero, IntPtr.Zero)) : 1;

    public int LineHeight => Font.Height;

    public void ScrollLines(int delta)
    {
        if (delta != 0 && IsHandleCreated)
        {
            SendMessage(Handle, EM_LINESCROLL, IntPtr.Zero, delta);
            if (_markdown) Invalidate();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0201 && _markdown && !_imeComposing) // WM_LBUTTONDOWN
        {
            long packed = m.LParam.ToInt64();
            var point = new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff));
            string source = Text;
            var preview = MemoMarkdown.Parse(source, SelectionStart, SelectionLength);
            int hitIndex = GetCharIndexFromPosition(point);
            foreach (var span in MemoMarkdown.Parse(source, -1, 0))
            {
                if ((span.Style & MarkdownStyle.Checkbox) == 0) continue;
                int lineEnd = source.IndexOf('\n', span.Start);
                if (lineEnd < 0) lineEnd = source.Length;
                if (hitIndex < span.Start || hitIndex > lineEnd) continue;
                bool rendered = preview.Any(s => s.Start == span.Start && (s.Style & MarkdownStyle.Checkbox) != 0);
                RectangleF rect;
                if (rendered) rect = CheckboxBoundsForSpan(source, span);
                else
                {
                    int bracket = source.IndexOf('[', span.Start, span.Length);
                    if (bracket < 0) continue;
                    Point left = GetPositionFromCharIndex(bracket);
                    int closing = source.IndexOf(']', bracket, span.Start + span.Length - bracket);
                    if (closing < 0) continue;
                    Point right = GetPositionFromCharIndex(closing + 1);
                    rect = new RectangleF(left.X, left.Y, Math.Max(1, right.X - left.X), Font.Height);
                }
                if (rect.Contains(point))
                {
                    Focus();
                    CheckboxClicked?.Invoke(this, span);
                    return;
                }
            }
            _selecting = true;
        }
        if (m.Msg == 0x010D) // WM_IME_STARTCOMPOSITION
        {
            _imeComposing = true;
            string source = Text;
            // 改行まで選択して置換すると、直後の行も編集対象になる。
            _compositionLines = source == _formattedText ? ActiveLines(source, SelectionStart, SelectionLength + 1) : null;
        }
        if (m.Msg == 0x010E) // WM_IME_ENDCOMPOSITION
        {
            base.WndProc(ref m);
            _imeComposing = false;
            _compositionLines = null;
            if (_markdown) QueueMarkdown();
            else if (_formatDeferred) RefreshMarkdown();
            ImeCompositionEnded?.Invoke(this, EventArgs.Empty);
            return;
        }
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

        if (m.Msg is WM_COPY or WM_CUT)
        {
            int start = SelectionStart, length = SelectionLength;
            if (length > 0)
            {
                try
                {
                    WriteClipboard(Text.Substring(start, length));
                    if (m.Msg == WM_CUT)
                    {
                        InEditCommand = true;
                        try { SelectedText = ""; }
                        finally { InEditCommand = false; }
                    }
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
            return;
        }

        if (m.Msg == WM_PASTE)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    InEditCommand = true;
                    try { SelectedText = Clipboard.GetText(); }
                    finally { InEditCommand = false; }
                }
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
            return;
        }

        if (m.Msg == WM_CLEAR)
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

        if (m.Msg == WM_PAINT)
        {
            IntPtr regionHandle = CreateRectRgn(0, 0, 0, 0);
            try
            {
                int kind = GetUpdateRgn(Handle, regionHandle, false);
                using var region = kind > 1 ? Region.FromHrgn(regionHandle) : new Region(Rectangle.Empty);
                base.WndProc(ref m);
                DrawMarkdownMarkers(region);
            }
            finally { DeleteObject(regionHandle); }
            int first = FirstVisibleLine;
            if (first != _lastFirst)
            {
                _lastFirst = first;
                if (_markdown) Invalidate();
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
            return;
        }
        if (m.Msg == 0x0200 && _markdown && _selecting && ((long)m.WParam & 5) == 1) // WM_MOUSEMOVE / MK_LBUTTON（Shift 選択は標準処理）
        {
            long packed = m.LParam.ToInt64();
            var point = new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff));
            base.WndProc(ref m); // RichEdit のスクロールを維持する
            int caret = GetCharIndexFromPosition(point);
            SendMessage(Handle, 0x00B1, (IntPtr)_dragAnchor, (IntPtr)caret);
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == 0x0201 && _selecting) _dragAnchor = SelectionStart;
        if (_markdown && m.Msg is 0x0114 or 0x0115) Invalidate(); // WM_HSCROLL / WM_VSCROLL
        if (m.Msg is 0x0202 or 0x0215) // WM_LBUTTONUP / WM_CAPTURECHANGED
        {
            if (_selecting)
            {
                _selecting = false;
                if (_formatDeferred) { _formatDeferred = false; if (_markdown) QueueMarkdown(); else RefreshMarkdown(); }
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
