using System.Drawing.Drawing2D;

namespace ComfyMonitor;

/// <summary>時刻アラームの設定ダイアログ。</summary>
internal sealed class ClockAlarmForm : Form
{
    private readonly OverlayTheme _theme;
    private readonly int[] _time;
    private readonly Font _timeFont;
    public DateTime? AlarmAt { get; private set; }

    public ClockAlarmForm(OverlayTheme theme, DateTime now)
    {
        _theme = theme;
        _time = [now.Hour, now.Minute, now.Second];
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(342, 220);
        DoubleBuffered = true;
        BackColor = OverlayForm.ThemeBackground(theme);
        ForeColor = OverlayForm.ClockColor(theme);
        Font = new Font("Consolas", 10F, theme == OverlayTheme.Classic ? FontStyle.Regular : FontStyle.Bold);
        _timeFont = new Font("Consolas", 27F, theme == OverlayTheme.Classic ? FontStyle.Regular : FontStyle.Bold);

        for (int i = 0; i < 3; i++)
        {
            int part = i;
            int x = 40 + i * 88;
            var up = MakeButton("▲", new Rectangle(x, 28, 70, 34));
            up.Click += (_, _) => Adjust(part, 1);
            Controls.Add(up);
            var down = MakeButton("▼", new Rectangle(x, 121, 70, 34));
            down.Click += (_, _) => Adjust(part, -1);
            Controls.Add(down);
        }
        RefreshTime();
        var set = MakeButton("SET", new Rectangle(62, 172, 100, 32));
        set.Click += (_, _) => SetAlarm();
        var close = MakeButton("CLOSE", new Rectangle(180, 172, 100, 32));
        close.DialogResult = DialogResult.Cancel;
        Controls.Add(set);
        Controls.Add(close);
        AcceptButton = set;
        CancelButton = close;
    }

    private void Adjust(int part, int delta)
    {
        int range = part == 0 ? 24 : 60;
        _time[part] = (_time[part] + delta + range) % range;
        RefreshTime();
    }

    private void RefreshTime()
    {
        AccessibleName = $"{_time[0]:00}:{_time[1]:00}:{_time[2]:00}";
        Invalidate(new Rectangle(20, 64, ClientSize.Width - 40, 55));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_theme == OverlayTheme.Classic)
        {
            using var pen = new Pen(Color.Gray);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
        else
        {
            OverlayForm.DrawFrame(e.Graphics, ClientSize, 255, _theme == OverlayTheme.Cyberpunk, OverlayForm.ThemePadding(1));
        }
        using var brush = new SolidBrush(ForeColor);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        for (int i = 0; i < _time.Length; i++)
        {
            int x = 40 + i * 88;
            e.Graphics.DrawString(_time[i].ToString("00"), _timeFont, brush, new RectangleF(x, 64, 70, 55), format);
            if (i < 2)
                e.Graphics.DrawString(":", _timeFont, brush, new RectangleF(x + 70, 64, 18, 55), format);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timeFont.Dispose();
        base.Dispose(disposing);
    }

    private void SetAlarm()
    {
        int hour = _time[0], minute = _time[1], second = _time[2];
        var now = DateTime.Now;
        if (ClockAlarmSchedule.RequiresTomorrowConfirmation(now, hour, minute, second))
        {
            var answer = MessageBox.Show(this,
                "指定した時刻は今日すでに過ぎている。翌日のこの時刻に設定する？",
                "翌日のアラーム", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
        }
        AlarmAt = ClockAlarmSchedule.Target(now, hour, minute, second);
        DialogResult = DialogResult.OK;
        Close();
    }

    private Button MakeButton(string text, Rectangle bounds)
    {
        var button = new Button { Text = text, Bounds = bounds, FlatStyle = FlatStyle.Flat,
            BackColor = BackColor, ForeColor = ForeColor, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = _theme == OverlayTheme.Classic ? Color.Gray : ForeColor;
        button.FlatAppearance.MouseOverBackColor = _theme == OverlayTheme.Cyberpunk
            ? Color.FromArgb(110, 12, 83) : Color.FromArgb(12, 62, 79);
        return button;
    }
}
