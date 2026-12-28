using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ComfyMonitor;

/// <summary>標準スクロールバーを使わず、テーマに合わせて描くメモのタブ列。</summary>
internal sealed class MemoTabBar : Control
{
    private string[] _names = [];
    private int _selected;
    private OverlayTheme _theme;
    private double _scale = 1;
    private int _dpi = 96;
    private int _offset;
    private int _hover = -1;
    private Point _mouse = new(-1, -1);
    private bool _revealSelected;
    private MemoTabNameBox? _editor;
    private int _editIndex = -1;
    private int _pressedTab = -1;
    private Point _pressPoint;
    private bool _dragging;
    private int _dropSlot = -1;
    private int _renameClickTarget = -1;
    private Rectangle _renameClickBounds;
    private MouseButtons _renameClickButton;
    private bool _renameClickClose;

    public event Action? AddRequested;
    public event Action<int>? SelectRequested;
    public event Action<int>? RenameRequested;
    public event Action<int, string>? RenameCommitted;
    public event Action<int, int>? ReorderRequested;
    public event Action<int>? DeleteRequested;
    public event Action<int, Point>? MenuRequested;

    public MemoTabBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.StandardDoubleClick, true);
        AccessibleName = "メモのタブ";
        TabStop = false;
    }

    internal void UpdateTabs(string[] names, int selected, OverlayTheme theme, double scale, int dpi)
    {
        bool selectedChanged = selected != _selected || names.Length != _names.Length;
        _names = names;
        _selected = selected;
        _theme = theme;
        _scale = scale;
        _dpi = Math.Max(96, dpi);
        _revealSelected |= selectedChanged;
        Invalidate();
    }

    private float Factor => (float)(_scale * _dpi / 96.0);
    // 計測と描画で同じピクセルサイズを使い、描画先の Graphics の DPI に依存しない。
    private Font CreateTabFont() => new(MemoForm.TextFontFamily, MemoForm.BaseFontSize * Factor * (96f / 72f), FontStyle.Regular, GraphicsUnit.Pixel);

    internal void BeginRename(int index)
    {
        if (index < 0 || index >= _names.Length) return;
        FinishRename(true);
        _editIndex = index;
        _revealSelected = true;
        var layout = CurrentLayout();
        var rect = Rectangle.Intersect(layout.Tabs[index], layout.View);
        if (_names.Length > 1)
            rect.Width = Math.Max(0, Math.Min(rect.Right, CloseRect(layout.Tabs[index]).Left) - rect.Left);
        int pad = Math.Max(2, (int)Math.Round(4 * Factor));
        rect.Inflate(-pad, -Math.Max(1, (int)Math.Round(2 * Factor)));
        if (rect.Width <= 0 || rect.Height <= 0) { _editIndex = -1; return; }
        _editor = new MemoTabNameBox { Text = _names[index], MaxLength = 100, BorderStyle = BorderStyle.None,
            Font = CreateTabFont(), BackColor = _theme switch { OverlayTheme.SciFi => Color.FromArgb(12, 43, 57), OverlayTheme.Cyberpunk => Color.FromArgb(45, 12, 48), _ => Color.FromArgb(51, 51, 58) },
            ForeColor = ForeColor, Bounds = rect };
        _editor.CommitRequested += () => FinishRename(true);
        _editor.CancelRequested += () => FinishRename(false);
        _editor.LostFocus += (_, _) => FinishRename(true);
        Controls.Add(_editor);
        _editor.BringToFront();
        _editor.SelectAll();
        _editor.Focus();
    }

    internal void FinishRename(bool commit)
    {
        if (_editor is null) return;
        var editor = _editor;
        int index = _editIndex;
        string name = editor.Text;
        _editor = null;
        _editIndex = -1;
        Controls.Remove(editor);
        var font = editor.Font;
        editor.Dispose();
        font.Dispose();
        if (commit && !string.IsNullOrWhiteSpace(name)) RenameCommitted?.Invoke(index, name);
        Invalidate();
    }

    private MemoTabBarLayout LayoutFor(Graphics g)
    {
        using var font = CreateTabFont();
        int min = Math.Max(1, (int)Math.Round(54 * Factor));
        int max = Math.Max(min, (int)Math.Round(145 * Factor));
        int extra = Math.Max(1, (int)Math.Round((_names.Length > 1 ? 33 : 18) * Factor));
        int[] widths = _names.Select(n => Math.Clamp((int)Math.Ceiling(g.MeasureString(n, font).Width) + extra, min, max)).ToArray();
        var layout = MemoTabBarLayout.Create(ClientSize, widths, _offset);
        if (_revealSelected && _selected >= 0 && _selected < widths.Length)
        {
            int left = widths.Take(_selected).Sum();
            int right = left + widths[_selected];
            if (left < layout.Offset) _offset = left;
            else if (right > layout.Offset + layout.View.Width) _offset = right - layout.View.Width;
            layout = MemoTabBarLayout.Create(ClientSize, widths, _offset);
            _revealSelected = false;
        }
        _offset = layout.Offset;
        return layout;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(BackColor);
        var layout = LayoutFor(g);
        using var font = CreateTabFont();
        Color accent = _theme switch { OverlayTheme.SciFi => Color.FromArgb(110, 230, 255), OverlayTheme.Cyberpunk => Color.FromArgb(255, 70, 200), _ => Color.FromArgb(145, 145, 158) };
        Color active = _theme switch { OverlayTheme.SciFi => Color.FromArgb(12, 43, 57), OverlayTheme.Cyberpunk => Color.FromArgb(45, 12, 48), _ => Color.FromArgb(51, 51, 58) };
        Color inactive = _theme switch { OverlayTheme.SciFi => Color.FromArgb(6, 25, 37), OverlayTheme.Cyberpunk => Color.FromArgb(26, 8, 33), _ => Color.FromArgb(30, 30, 35) };
        using var format = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var state = g.Save();
        g.SetClip(layout.View);
        for (int i = 0; i < layout.Tabs.Length; i++)
        {
            var rect = layout.Tabs[i];
            if (!rect.IntersectsWith(layout.View)) continue;
            bool selected = i == _selected;
            float notch = selected && _theme is OverlayTheme.SciFi or OverlayTheme.Cyberpunk
                ? Math.Max(0, Math.Min(4 * Factor, Math.Min(rect.Width, rect.Height) - 2))
                : 0;
            using var fill = new SolidBrush(selected ? active : inactive);
            if (notch > 0)
            {
                g.FillPolygon(fill, new PointF[]
                {
                    new(rect.Left, rect.Top + 1 + notch), new(rect.Left + notch, rect.Top + 1),
                    new(rect.Right - 1, rect.Top + 1), new(rect.Right - 1, rect.Bottom), new(rect.Left, rect.Bottom)
                });
            }
            else
                g.FillRectangle(fill, rect.X, rect.Y + 1, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
            if (selected)
            {
                using var pen = new Pen(accent, Math.Max(1, Factor));
                g.DrawLine(pen, rect.Left + 2, rect.Bottom - 1, rect.Right - 2, rect.Bottom - 1);
                if (notch > 0)
                    g.DrawLine(pen, rect.Left, rect.Top + 1 + notch, rect.Left + notch, rect.Top + 1);
            }
            using var text = new SolidBrush(selected ? ForeColor : Color.FromArgb(165, 170, 180));
            int pad = Math.Max(3, (int)Math.Round(6 * Factor));
            int closeWidth = _names.Length > 1 ? Math.Max(12, (int)Math.Round(17 * Factor)) : 0;
            var textRect = new RectangleF(rect.Left + pad, rect.Top, Math.Max(0, rect.Width - 2 * pad - closeWidth), rect.Height);
            g.DrawString(_names[i], font, text, textRect, format);
            if (_names.Length > 1 && (selected || _hover == i))
                DrawGlyph(g, "×", font, i == _hover ? accent : Color.FromArgb(180, 185, 195), CloseRect(rect));
        }
        g.Restore(state);
        if (_dragging && _dropSlot >= 0)
        {
            int x = _dropSlot == layout.Tabs.Length ? layout.Tabs[^1].Right : layout.Tabs[_dropSlot].Left;
            x = Math.Clamp(x, layout.View.Left, layout.View.Right);
            using var marker = new Pen(accent, Math.Max(2, 2 * Factor));
            g.DrawLine(marker, x, 2, x, Height - 2);
        }
        DrawGlyph(g, "+", font, layout.Add.Contains(_mouse) ? accent : Color.FromArgb(175, 180, 190), layout.Add);
        if (layout.Overflow)
        {
            DrawGlyph(g, "‹", font, layout.Left.Contains(_mouse) ? accent : Color.FromArgb(125, 150, 160), layout.Left);
            DrawGlyph(g, "›", font, layout.Right.Contains(_mouse) ? accent : Color.FromArgb(125, 150, 160), layout.Right);
        }
    }

    private static void DrawGlyph(Graphics g, string glyph, Font font, Color color, Rectangle rect)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(glyph, font, brush, rect, format);
    }

    private Rectangle CloseRect(Rectangle rect)
    {
        int width = Math.Max(12, (int)Math.Round(17 * Factor));
        return new Rectangle(rect.Right - width, rect.Top, width, rect.Height);
    }

    private MemoTabBarLayout CurrentLayout()
    {
        using var g = CreateGraphics();
        return LayoutFor(g);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        var layout = CurrentLayout();
        if (_pressedTab >= 0)
        {
            var threshold = new Rectangle(_pressPoint.X - SystemInformation.DragSize.Width / 2, _pressPoint.Y - SystemInformation.DragSize.Height / 2, SystemInformation.DragSize.Width, SystemInformation.DragSize.Height);
            if (!threshold.Contains(e.Location)) _dragging = true;
            if (_dragging)
            {
                if (layout.Overflow && e.X <= layout.View.Left) _offset = Math.Max(0, _offset - Math.Max(1, Height));
                else if (layout.Overflow && e.X >= layout.View.Right) _offset += Math.Max(1, Height);
                layout = CurrentLayout();
                _dropSlot = layout.Tabs.Length;
                for (int i = 0; i < layout.Tabs.Length; i++)
                    if (e.X < layout.Tabs[i].Left + layout.Tabs[i].Width / 2) { _dropSlot = i; break; }
            }
        }
        _hover = layout.HitTab(e.Location);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _renameClickTarget = -1;
        if (_editor is not null)
        {
            var before = CurrentLayout();
            int target = before.HitTab(e.Location);
            if (target >= 0)
            {
                _renameClickTarget = target;
                _renameClickBounds = Rectangle.Intersect(before.Tabs[target], before.View);
                _renameClickButton = e.Button;
                _renameClickClose = _names.Length > 1 && CloseRect(before.Tabs[target]).Contains(e.Location);
            }
            FinishRename(true);
        }
        _pressedTab = -1;
        _dragging = false;
        _dropSlot = -1;
        if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
        var layout = CurrentLayout();
        int index = layout.HitTab(e.Location);
        if (index >= 0 && (_names.Length <= 1 || !CloseRect(layout.Tabs[index]).Contains(e.Location)))
        {
            _pressedTab = index;
            _pressPoint = e.Location;
            Capture = true;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        _pressedTab = -1;
        _dragging = false;
        _dropSlot = -1;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        _mouse = new Point(-1, -1);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var layout = CurrentLayout();
        if (!layout.Overflow) return;
        _offset += e.Delta > 0 ? -Math.Max(1, Height * 2) : Math.Max(1, Height * 2);
        _offset = MemoTabBarLayout.Create(ClientSize, layout.Widths, _offset).Offset;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging && e.Button == MouseButtons.Left)
        {
            int from = _pressedTab;
            int to = _dropSlot > from ? _dropSlot - 1 : _dropSlot;
            _dragging = false; _pressedTab = -1; _dropSlot = -1; Capture = false;
            Invalidate();
            if (from >= 0 && to >= 0) ReorderRequested?.Invoke(from, to);
            return;
        }
        _pressedTab = -1;
        Capture = false;
        int originalTarget = _renameClickTarget;
        _renameClickTarget = -1;
        if (originalTarget >= 0 && e.Button == _renameClickButton && _renameClickBounds.Contains(e.Location))
        {
            if (e.Button == MouseButtons.Right) MenuRequested?.Invoke(originalTarget, e.Location);
            else if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && _renameClickClose)) DeleteRequested?.Invoke(originalTarget);
            else if (e.Button == MouseButtons.Left && e.Clicks == 1) SelectRequested?.Invoke(originalTarget);
            return;
        }
        var layout = CurrentLayout();
        if (e.Button == MouseButtons.Left && e.Clicks == 1)
        {
            if (layout.Add.Contains(e.Location)) { AddRequested?.Invoke(); return; }
            if (layout.Overflow && layout.Left.Contains(e.Location)) { _offset = Math.Max(0, _offset - Height * 2); Invalidate(); return; }
            if (layout.Overflow && layout.Right.Contains(e.Location)) { _offset += Height * 2; Invalidate(); return; }
        }
        int index = layout.HitTab(e.Location);
        if (index < 0) return;
        if (e.Button == MouseButtons.Right) MenuRequested?.Invoke(index, e.Location);
        else if (e.Button == MouseButtons.Middle) DeleteRequested?.Invoke(index);
        else if (e.Button == MouseButtons.Left && e.Clicks == 1)
        {
            if (_names.Length > 1 && CloseRect(layout.Tabs[index]).Contains(e.Location)) DeleteRequested?.Invoke(index);
            else SelectRequested?.Invoke(index);
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        var layout = CurrentLayout();
        int index = layout.HitTab(e.Location);
        if (index >= 0 && (_names.Length <= 1 || !CloseRect(layout.Tabs[index]).Contains(e.Location))) RenameRequested?.Invoke(index);
    }
}

/// <summary>IME 変換中の Enter は入力欄の確定に使う。</summary>
internal sealed class MemoTabNameBox : TextBox
{
    private bool _composing;
    public event Action? CommitRequested;
    public event Action? CancelRequested;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x010D) _composing = true;
        if (m.Msg == 0x010E) _composing = false;
        base.WndProc(ref m);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_composing && keyData == Keys.Enter) { CommitRequested?.Invoke(); return true; }
        if (!_composing && keyData == Keys.Escape) { CancelRequested?.Invoke(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

/// <summary>タブ表示範囲と送りボタンの配置。描画・ヒット判定で共有する。</summary>
internal sealed record MemoTabBarLayout(Rectangle View, Rectangle Add, Rectangle Left, Rectangle Right, Rectangle[] Tabs, int[] Widths, int Offset, bool Overflow)
{
    internal static MemoTabBarLayout Create(Size size, int[] widths, int offset)
    {
        int w = Math.Max(0, size.Width), h = Math.Max(0, size.Height);
        int addWidth = Math.Min(w, h);
        bool overflow = widths.Sum() > w - addWidth;
        int arrow = overflow ? Math.Min(Math.Max(1, h * 2 / 3), Math.Max(0, (w - addWidth) / 2)) : 0;
        int viewWidth = Math.Max(0, w - addWidth - arrow * 2);
        int maxOffset = Math.Max(0, widths.Sum() - viewWidth);
        offset = Math.Clamp(offset, 0, maxOffset);
        var view = new Rectangle(arrow, 0, viewWidth, h);
        int x = view.Left - offset;
        var tabs = new Rectangle[widths.Length];
        for (int i = 0; i < widths.Length; i++) { tabs[i] = new Rectangle(x, 0, widths[i], h); x += widths[i]; }
        return new(view, new Rectangle(w - addWidth, 0, addWidth, h), new Rectangle(0, 0, arrow, h), new Rectangle(view.Right, 0, arrow, h), tabs, widths, offset, overflow);
    }

    internal int HitTab(Point point)
    {
        if (!View.Contains(point)) return -1;
        for (int i = 0; i < Tabs.Length; i++) if (Tabs[i].Contains(point)) return i;
        return -1;
    }
}
