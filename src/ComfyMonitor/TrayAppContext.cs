using System.Diagnostics;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// アプリ全体のまとめ役。UI スレッド上の WinForms Timer で定期取得し、トレイとオーバーレイを更新する。
/// </summary>
internal sealed class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly ComfyClient _comfy;
    private readonly NvmlGpuMonitor _gpu;
    private readonly QueueTracker _tracker = new();
    private readonly NotifyIcon _tray;
    private readonly OverlayForm _overlay;
    private readonly ToolStripMenuItem _overlayItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly System.Windows.Forms.Timer _timer;

    private bool _polling;
    private LastRunInfo? _lastRun;
    private string _iconKey = "";

    public TrayAppContext(AppSettings settings)
    {
        _settings = settings;
        _comfy = new ComfyClient(settings.BaseUrl);
        _gpu = new NvmlGpuMonitor(settings.GpuIndex);

        _overlayItem = new ToolStripMenuItem("オーバーレイを表示", null, (_, _) => ToggleOverlay())
        {
            Checked = settings.OverlayVisible,
        };
        _startupItem = new ToolStripMenuItem("Windows 起動時に開始", null, (_, _) => ToggleStartup());

        var menu = new ContextMenuStrip();
        menu.Items.Add(_overlayItem);
        menu.Items.Add("ComfyUI を開く", null, (_, _) => OpenUrl(_settings.BaseUrl));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startupItem);
        menu.Items.Add("設定ファイルを開く", null, (_, _) => OpenUrl(AppSettings.FilePath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => _startupItem.Checked = SafeIsStartupEnabled();

        _tray = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Text = "ComfyUI Monitor",
            Visible = true,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleOverlay();
            }
        };
        SetTrayIcon(null);

        _overlay = new OverlayForm(settings, menu);
        _overlay.LocationCommitted += (_, p) =>
        {
            _settings.OverlayX = p.X;
            _settings.OverlayY = p.Y;
            _settings.Save();
        };
        _overlay.ScaleCommitted += (_, s) =>
        {
            _settings.OverlayScale = s;
            _settings.Save();
        };
        _overlay.UpdateView(null, null, _gpu.Read(), settings.TempWarnC);
        if (settings.OverlayVisible)
        {
            _overlay.Show();
        }

        _timer = new System.Windows.Forms.Timer { Interval = settings.PollIntervalMs };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        if (_polling)
        {
            return; // 前回の取得がまだ終わっていない
        }

        _polling = true;
        try
        {
            int? queue = await _comfy.GetQueueRemainingAsync();

            // max_items=1 なので応答は小さい。未接続中は直前の値を表示し続ける
            if (queue is not null)
            {
                _lastRun = await _comfy.GetLastRunAsync();
            }

            var gpu = _gpu.Read();
            var done = _tracker.Update(queue, DateTime.Now);

            _overlay.UpdateView(queue, _lastRun, gpu, _settings.TempWarnC);
            SetTrayIcon(queue);
            _tray.Text = Truncate(BuildTooltip(queue, _lastRun, gpu), 127);

            if (done is not null && _settings.NotifyOnQueueDone)
            {
                _tray.ShowBalloonTip(
                    5000,
                    "ComfyUI キュー完了",
                    $"{done.PromptCount} 件 / 合計 {Format.Duration(done.Elapsed)} / 最後 {Format.LastRun(_lastRun)}",
                    _lastRun?.Status == "error" ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            _polling = false;
        }
    }

    private static string BuildTooltip(int? queue, LastRunInfo? last, GpuSnapshot? gpu)
    {
        string q = queue is int n ? $"Queue {n}" : "ComfyUI 未接続";
        string g = gpu is GpuSnapshot s
            ? $"GPU {s.UtilPercent}% {s.TempC}°C\nVRAM {Format.Gb(s.MemUsed)}/{Format.Gb(s.MemTotal)}GB ({s.MemPercent:0}%)"
            : "GPU N/A";
        return $"{q}\nLast {Format.LastRun(last)}\n{g}";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    // ---- トレイアイコン（キュー数を描画） ----

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private void SetTrayIcon(int? queue)
    {
        string key = queue switch
        {
            null => "x",
            > 99 => "99+",
            int n => n.ToString(),
        };
        if (key == _iconKey)
        {
            return; // GDI ハンドルを無駄に作らない
        }

        _iconKey = key;
        Color bg = queue switch
        {
            null => Color.DimGray,
            0 => Color.FromArgb(70, 70, 80),
            _ => Color.FromArgb(0, 120, 215),
        };
        string text = key == "99+" ? "99" : key == "x" ? "-" : key;

        using var bmp = new Bitmap(32, 32);
        using (var gfx = Graphics.FromImage(bmp))
        {
            gfx.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            gfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var brush = new SolidBrush(bg);
            gfx.FillEllipse(brush, 0, 0, 31, 31);
            float size = text.Length >= 2 ? 15f : 19f;
            using var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            gfx.DrawString(text, font, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
        }

        IntPtr h = bmp.GetHicon();
        var newIcon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        var old = _tray.Icon;
        _tray.Icon = newIcon;
        old?.Dispose();
    }

    // ---- メニュー操作 ----

    private void ToggleOverlay()
    {
        bool show = !_overlay.Visible;
        if (show)
        {
            _overlay.Show();
        }
        else
        {
            _overlay.Hide();
        }

        _overlayItem.Checked = show;
        _settings.OverlayVisible = show;
        _settings.Save();
    }

    private void ToggleStartup()
    {
        try
        {
            StartupRegistration.SetEnabled(!StartupRegistration.IsEnabled());
            _startupItem.Checked = StartupRegistration.IsEnabled();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"スタートアップ登録に失敗: {ex.Message}", "ComfyUI Monitor",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static bool SafeIsStartupEnabled()
    {
        try { return StartupRegistration.IsEnabled(); }
        catch (Exception) { return false; }
    }

    private static void OpenUrl(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _tray.Visible = false; // 先に消さないとトレイに残骸が残る
        _tray.Icon?.Dispose();
        _tray.Dispose();
        _overlay.Close();
        _gpu.Dispose();
        _comfy.Dispose();
        base.ExitThreadCore();
    }
}
