using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ComfyMonitor;

/// <summary>タイマー行に出す内容。変わったときだけ描き直す。</summary>
internal readonly record struct TimerView(
    string Time, double Fraction, TimerTone Tone, bool Running, bool CanStart, TimerUnit Unit);

/// <summary>タイマーのボタンを押した。Steps は + / - の増減の数（符号つき）。ほかのボタンは 0。</summary>
internal sealed record TimerButtonEventArgs(TimerButton Button, int Steps);

/// <summary>オーバーレイのうち、タイマー行と視覚通知（パルス・フラッシュ）の部分。</summary>
internal sealed partial class OverlayForm
{
    private bool _timerShown; // タイマーの行を出す（タイマーフォーカスでは、これに関係なく出す）
    private bool _timerLarge;
    private TimerView _timer = new("00:00", 1, TimerTone.Normal, false, false, TimerUnit.Minute);
    private Font? _timerGlyphFont;
    private int _hotTimerButton = -1;

    // 押しているタイマーのボタン。+ / - は、離すか長押しで確定する
    private (TimerButton Button, HoldRepeat Hold)? _press;
    private readonly System.Windows.Forms.Timer _pressTimer = new() { Interval = 30 };

    private readonly VisualAlert _alert = new();
    private const int AlertFrameMs = 30;
    private readonly System.Windows.Forms.Timer _alertTimer = new() { Interval = AlertFrameMs };
    public event EventHandler? TimerFlashExpired;

    /// <summary>タイマーのボタンが押された（長押しの繰り返しも含む）。</summary>
    public event EventHandler<TimerButtonEventArgs>? TimerButtonPressed;
    /// <summary>オーバーレイをクリックして視覚通知を解除した。</summary>
    public Func<bool>? TimerResetOnClick;

    private static long Now => Environment.TickCount64;

    private void InitTimer(AppSettings settings)
    {
        _timerShown = settings.ShowTimer;
        _timerLarge = settings.TimerLarge;
        _alert.Enabled = settings.VisualAlerts;
        _alert.SetDuration(settings.VisualAlertDurationSec, Now);
        _pressTimer.Tick += (_, _) => TrackTimerPress();
        _alertTimer.Tick += (_, _) => RefreshAlert(animate: true);
    }

    private void DisposeTimerResources()
    {
        _pressTimer.Dispose();
        _alertTimer.Dispose();
        _timerGlyphFont?.Dispose();
    }

    // ---- 表示の切り替え ----

    public void SetTimerShown(bool shown)
    {
        if (_timerShown == shown) return;
        ResizeAnchored(() => _timerShown = shown);
    }

    public void SetTimerLarge(bool large)
    {
        if (_timerLarge == large) return;
        ResizeAnchored(() =>
        {
            _timerLarge = large;
            RebuildTimerRow();
        });
    }

    /// <summary>タイマーの値を反映する。表示が変わらなければ何もしない。</summary>
    public void SetTimerView(TimerView view)
    {
        if (view == _timer) return;
        _timer = view;
        RebuildTimerRow();
        Render();
    }

    private Row TimerRow()
    {
        Color ink = _timer.Tone switch
        {
            TimerTone.Low => Color.Yellow,
            TimerTone.Critical => Color.FromArgb(255, 80, 70),
            _ => _theme switch
            {
                OverlayTheme.SciFi => Color.FromArgb(110, 230, 255),
                OverlayTheme.Cyberpunk => Color.FromArgb(255, 120, 215),
                _ => Normal,
            },
        };
        return new Row(_timer.Time, ink, null, default, Kind: OverlayRows.Timer, Big: _timerLarge);
    }

    private void RebuildTimerRow()
    {
        int i = Array.FindIndex(_built, r => r.Kind == OverlayRows.Timer);
        if (i < 0) return;
        _built[i] = TimerRow();
        int before = ClientSize.Width;
        RefreshRowSets();
        ApplyLayout(); // 超過が長くなると、文字が増えて幅が広がることがある
        if (ClientSize.Width != before) KeepOnScreen();
    }

    // ---- 寸法 ----

    private int TimerButtonHeight => RowHeight - Gap;

    private int TimerSpacing => Math.Max(1, Gap / 2);

    private Rectangle[] LayoutTimerButtons(Rectangle row)
    {
        int height = TimerLayout.FitButtonHeight(row.Width, TimerButtonHeight, TimerSpacing);
        return TimerLayout.ButtonRects(row, height, TimerSpacing);
    }

    private Rectangle[] TimerButtonRects()
    {
        var rows = CurrentRows;
        int i = Array.FindIndex(rows, r => r.Kind == OverlayRows.Timer);
        if (i < 0) return [];
        var size = ClientSize;
        int offsetY = CurrentPreview && PreviewOnTop ? PreviewBox(RowsHeight(rows), size, true).Bottom : 0;
        var row = new Rectangle(Pad, offsetY + Pad + RowTop(rows, i), size.Width - Pad * 2, HeightOf(rows[i]) - Gap);
        return LayoutTimerButtons(row);
    }

    private int HitTimerButton(Point client) => Array.FindIndex(TimerButtonRects(), r => r.Contains(client));

    /// <summary>今広げると、カーソルの下のタイマー行が上へ動くか。</summary>
    private bool WouldMoveTimerRow(Point cursor)
    {
        int i = Array.FindIndex(_rows, r => r.Kind == OverlayRows.Timer);
        if (i < 0) return false;
        int top = Pad + RowTop(_rows, i);
        int y = cursor.Y - Top;
        if (y < top - Gap || y >= top + HeightOf(_rows[i])) return false;

        var extra = _extraRows.Sum(HeightOf) + (_previewEnabled ? ClientSize.Width - Pad : 0);
        return OverlayMode.Expand(Bounds, Height + extra, Screen.FromPoint(Location).Bounds).Up;
    }

    // ---- ボタンの操作 ----

    private bool TimerButtonEnabled(TimerButton button) => button switch
    {
        TimerButton.Start => !_timer.Running && _timer.CanStart,
        TimerButton.Pause => _timer.Running,
        TimerButton.Reset => true,
        _ => !_timer.Running, // 時間の編集は止まっているときだけ
    };

    private void PressTimerButton(TimerButton button)
    {
        _doubleClickTimer.Stop();
        _clicks.Reset(); // ボタンは、表示モードの切り替え・メモ欄の出し入れに数えない
        if (!TimerButtonEnabled(button)) return;

        _press = (button, new HoldRepeat(Now));
        if (button is TimerButton.Plus or TimerButton.Minus)
        {
            _pressTimer.Start(); // 離すか、長押しで増減する
        }
        else
        {
            TimerButtonPressed?.Invoke(this, new TimerButtonEventArgs(button, 0));
        }

        Render();
    }

    private void TrackTimerPress()
    {
        if (_press is not { } press) return;
        if (!MouseButtons.HasFlag(MouseButtons.Left))
        {
            CancelTimerPress(); // 離したのに MouseUp が届かなかった
            return;
        }

        int step = CountdownTimer.RepeatStep(_timer.Unit);
        if (step == 0 || HitTimerButton(PointToClient(Cursor.Position)) != (int)press.Button) return;
        if (press.Hold.Poll(Now))
        {
            TimerButtonPressed?.Invoke(this, new TimerButtonEventArgs(press.Button, Sign(press.Button) * step));
        }
    }

    private void ReleaseTimerButton(Point client)
    {
        if (_press is not { } press) return;
        CancelTimerPress();
        // 長押しで繰り返した後は、離しても足さない。ボタンの外で離したら何もしない
        if (press.Button is TimerButton.Plus or TimerButton.Minus && !press.Hold.Repeated
            && HitTimerButton(client) == (int)press.Button)
        {
            TimerButtonPressed?.Invoke(this, new TimerButtonEventArgs(press.Button, Sign(press.Button)));
        }
    }

    private static int Sign(TimerButton button) => button == TimerButton.Plus ? 1 : -1;

    private void CancelTimerPress()
    {
        _pressTimer.Stop();
        if (_press is null) return;
        _press = null;
        _hoverClock.Restart();
        Render();
    }

    private void SetHotTimerButton(int index)
    {
        if (index == _hotTimerButton) return;
        _hotTimerButton = index;
        Render();
    }

    // ---- 描画 ----

    private void DrawTimerBar(Graphics g, Rectangle rect, Row row, byte alpha, bool styled, bool cyber, Brush track)
    {
        Color fill = _theme switch
        {
            OverlayTheme.SciFi => Color.FromArgb(12, 100, 130),
            OverlayTheme.Cyberpunk => Color.FromArgb(125, 25, 105),
            _ => Color.FromArgb(30, 90, 160),
        };
        if (styled)
        {
            DrawThemeBar(g, rect, row with { BarColor = fill }, _timer.Fraction, alpha, cyber);
            return;
        }

        g.FillRectangle(track, rect);
        float w = (float)(rect.Width * _timer.Fraction);
        if (w > 0.01f)
        {
            using var brush = new SolidBrush(Color.FromArgb(alpha, fill));
            g.FillRectangle(brush, rect.X, rect.Y, w, rect.Height);
        }
    }

    private void DrawTimerRow(Graphics g, Row row, Rectangle rect)
    {
        var buttons = LayoutTimerButtons(rect);
        var baseFont = row.Big ? _bigFont : _font;
        float availableWidth = Math.Max(1, buttons[0].Left - rect.Left - Gap * 3);
        float measuredWidth = g.MeasureString(row.Text, baseFont, PointF.Empty, StringFormat.GenericTypographic).Width;
        using var fittedFont = measuredWidth > availableWidth
            ? new Font(baseFont.FontFamily, Math.Max(1, baseFont.Size * availableWidth / measuredWidth), baseFont.Style, baseFont.Unit)
            : null;
        var font = fittedFont ?? baseFont;
        g.CompositingMode = CompositingMode.SourceOver;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var state = g.Save();
        g.SetClip(rect, CombineMode.Intersect);
        var glyphs = GlyphBounds(g, "0123456789:-", font);
        float top = rect.Top + (rect.Height - glyphs.Height) / 2 - glyphs.Top;
        var area = new RectangleF(rect.Left + Gap * 2, top, buttons[0].Left - rect.Left - Gap * 3, font.GetHeight(g) + 1);
        using (var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap })
        {
            // 暗い縁取りを付けて、バーの色や明滅（赤地に赤い数字）の上でも読めるようにする
            using var edge = new SolidBrush(Color.FromArgb(230, 0, 0, 0));
            using var ink = new SolidBrush(row.TextColor);
            int d = Math.Max(1, (int)Math.Round(_scale * (row.Big ? 2 : 1)));
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx != 0 || dy != 0) g.DrawString(row.Text, font, edge, area with { X = area.X + dx * d, Y = area.Y + dy * d }, sf);
                }
            }

            g.DrawString(row.Text, font, ink, area, sf);
        }

        DrawTimerButtons(g, buttons);
        g.Restore(state);
    }

    private void DrawTimerButtons(Graphics g, Rectangle[] rects)
    {
        float px = Math.Max(5f, rects[0].Height * 0.62f);
        if (_timerGlyphFont is null || Math.Abs(_timerGlyphFont.Size - px) > 0.01f)
        {
            _timerGlyphFont?.Dispose();
            _timerGlyphFont = new Font("Segoe MDL2 Assets", px, GraphicsUnit.Pixel);
        }

        using var letter = new Font("Segoe UI", px * 1.1f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var center = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        for (int i = 0; i < rects.Length; i++)
        {
            var button = (TimerButton)i;
            bool enabled = TimerButtonEnabled(button);
            bool selected = button == TimerButton.Hour && _timer.Unit == TimerUnit.Hour
                || button == TimerButton.Minute && _timer.Unit == TimerUnit.Minute
                || button == TimerButton.Second && _timer.Unit == TimerUnit.Second;
            bool hot = enabled && (i == _hotTimerButton || _press?.Button == button);
            Color back = selected ? (enabled ? Color.Gold : Color.FromArgb(125, 110, 40))
                : hot ? (_theme == OverlayTheme.Classic ? ButtonHot : Color.Teal)
                : _theme == OverlayTheme.Classic ? ButtonBack
                : _theme == OverlayTheme.Cyberpunk ? Color.FromArgb(110, 12, 83) : Color.FromArgb(12, 62, 79);
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var fill = new SolidBrush(Color.FromArgb(Math.Max((int)RowAlpha, 160), back)))
            {
                g.FillRectangle(fill, rects[i]);
            }

            g.CompositingMode = CompositingMode.SourceOver;
            using var fore = new SolidBrush(selected ? Color.Black : enabled ? Color.White : Color.FromArgb(115, 115, 122));
            var (text, font) = button switch
            {
                TimerButton.Start => ("\uE768", _timerGlyphFont),
                TimerButton.Pause => ("＝", letter),
                TimerButton.Plus => ("+", letter),
                TimerButton.Minus => ("−", letter),
                TimerButton.Hour => ("H", letter),
                TimerButton.Minute => ("M", letter),
                TimerButton.Second => ("S", letter),
                _ => ("\uE72C", _timerGlyphFont),
            };
            g.DrawString(text, font, fore, rects[i], center);
        }
    }

    // ---- 視覚通知 ----

    public void SetVisualAlerts(bool enabled, int durationSec)
    {
        if (_alert.SetDuration(durationSec, Now)) TimerFlashExpired?.Invoke(this, EventArgs.Empty);
        _alert.Enabled = enabled;
        RefreshAlert();
    }

    public bool TimerFlashActive => _alert.TimerFlashActive(Now);

    public void AlertTimerCompleted()
    {
        _alert.TimerCompleted(Now);
        RefreshAlert();
    }

    /// <summary>ComfyUI などの通知のパルス。</summary>
    public void AlertExternal()
    {
        long now = Now;
        ExpireAlerts(now);
        _alert.External(now);
        RefreshAlert();
    }

    public void ClearExternalAlert()
    {
        if (_alert.ClearExternal()) RefreshAlert();
    }

    public void SetCountdownWarning(bool active)
    {
        _alert.SetCountdownWarning(active, Now);
        RefreshAlert();
    }

    public void ClearTimerAlert()
    {
        _alert.ClearTimer();
        RefreshAlert();
    }

    private bool DismissAlert()
    {
        RefreshAlert();
        var kind = _alert.Kind;
        if (!_alert.Dismiss()) return false;
        AppLog.Write($"alert: クリックで解除（{kind}）");
        RefreshAlert();
        return true;
    }

    private AlertKind _loggedAlert;

    private void ExpireAlerts(long now)
    {
        if (_alert.Expire(now)) TimerFlashExpired?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshAlert(bool animate = false)
    {
        if (IsDisposed) return;
        long now = Now;
        ExpireAlerts(now);
        bool changed = _alert.Kind != _loggedAlert;
        if (changed)
        {
            _loggedAlert = _alert.Kind;
            AppLog.Write($"alert: {_loggedAlert}");
        }

        if (Visible && (changed || animate)) Render();

        // 表示中はフレームごと、非表示中は次の期限だけで起こす。
        long? waitMs = _alert.NextExpiryMs - now;
        if (Visible && _alert.Kind != AlertKind.None) waitMs = Math.Min(waitMs ?? AlertFrameMs, AlertFrameMs);
        if (waitMs is long wait) _alertTimer.Interval = (int)Math.Max(wait, 1);
        _alertTimer.Enabled = waitMs is not null;
    }

    /// <summary>明るさに応じた色を、背景とバーの上に重ねる。文字とボタンはこの後に描くので、隠れない。</summary>
    private void DrawAlertTint(Graphics g, Size size, bool styled, int pad)
    {
        double level = _alert.Level(Now);
        if (level <= 0) return;

        Color color = _alert.Kind == AlertKind.Flash ? Color.FromArgb(255, 55, 45) : Color.FromArgb(255, 150, 20);
        var state = g.Save();
        g.CompositingMode = CompositingMode.SourceOver;
        if (styled)
        {
            using var path = FramePath(size, pad);
            g.SetClip(path, CombineMode.Intersect);
        }

        using var brush = new SolidBrush(Color.FromArgb((int)Math.Round(level * 150), color));
        g.FillRectangle(brush, 0, 0, size.Width, size.Height);
        g.Restore(state);
    }
}
