using System.Diagnostics;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// アプリ全体のまとめ役。UI スレッド上の WinForms Timer で定期取得し、トレイとオーバーレイを更新する。
/// </summary>
internal sealed partial class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private ComfyClient _comfy;      // settings.json で Host/Port が変わったら作り直す
    private NvmlGpuMonitor _gpu;     // GpuIndex が変わったら作り直す
    private readonly SystemMonitor _sys = new();
    private readonly IoMonitor _io;
    private IoSnapshot _lastIo = IoSnapshot.Empty; // メニューにディスクを並べるのに使う
    private readonly List<ToolStripItem> _ioItems = []; // 「表示する項目」の末尾に足す、ディスクと通信量の項目
    private readonly SettingsWatcher _settingsWatcher;
    private readonly ToolStripMenuItem _coolDownItem;
    private readonly QueueTracker _tracker = new();
    private readonly EtaEstimator _eta = new();
    private readonly CoolDownTracker _cool = new();
    private readonly CoolDownReminder _coolRemind = new();
    private readonly NotifyIcon _tray;
    private readonly OverlayForm _overlay;
    private readonly MemoForm _memo;
    private readonly ShowDesktopShortcut _desktopShortcut;
    private readonly DesktopVisibility _desktopVisibility = new();
    private readonly ToolStripMenuItem _memoItem;
    private readonly ToolStripMenuItem _clockLargeItem;
    private readonly ToolStripMenuItem _clockAnalogItem;
    private readonly ToolStripMenuItem _memoConfirmItem;
    private readonly ToolStripMenuItem _overlayItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly Dictionary<OverlayRows, ToolStripMenuItem> _rowItems = [];
    private readonly Dictionary<DisplayMode, ToolStripMenuItem> _modeItems = [];
    private readonly System.Windows.Forms.Timer _timer;

    private bool _polling;
    private string? _exitReason; // ログに残す終了の理由。null なら呼び出し元を記録する
    private bool _loggedCoolWaiting;
    private bool _cooldownResumeChecked;

    // 起動時に冷却待ちを引き継ぐのは、最後の生成がこの時間内に終わっている場合だけ（ゲームなど別の負荷で熱いときに誤通知しない）
    private static readonly TimeSpan CoolDownResumeWindow = TimeSpan.FromMinutes(30);
    private int? _lastLoggedQueue = -1; // 起動して最初の値も記録するため、あり得ない値で始める
    private bool _previewLoading;
    private string? _previewPromptId; // プレビューに読み込み済み（または読み込み中）のプロンプト
    private readonly CancellationTokenSource _shutdown = new();

    // 拡大 3 倍でも粗くならない程度の長辺。これ以上はメモリだけ増える
    private const int PreviewMaxSide = 768;
    private LastRunInfo? _lastRun;
    private string _iconKey = "";

    /// <param name="launchedAtStartup">
    /// Windows 起動時の自動起動なら true。手動の起動と同じくオーバーレイを出す（Issue #30）。
    /// サインイン直後はモニターがまだ揃っていないことがあるので、しばらくは画面内へ寄せた位置を保存しない。
    /// </param>
    public TrayAppContext(AppSettings settings, bool launchedAtStartup = false)
    {
        _settings = settings;
        _comfy = new ComfyClient(settings.BaseUrl);
        _gpu = new NvmlGpuMonitor(settings.GpuIndex);
        _io = new IoMonitor(settings.NetworkAdapter);

        _overlayItem = new ToolStripMenuItem("オーバーレイを表示", null, (_, _) => ToggleOverlay())
        {
            Checked = settings.OverlayVisible,
        };
        _startupItem = new ToolStripMenuItem("Windows 起動時に開始", null, (_, _) => ToggleStartup());
        var rowsMenu = new ToolStripMenuItem("表示する項目");
        foreach (var (row, label) in OverlayRowSet.MenuItems)
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => ToggleRow(row));
            _rowItems[row] = item;
            rowsMenu.DropDownItems.Add(item);
        }

        // 時刻の行のすぐ下に、表示形式（2 倍の文字 / アナログ時計）の切り替えを置く
        var clockLargeItem = new ToolStripMenuItem("　時刻を大きく表示（2 倍の文字）", null, (_, _) => ToggleClockLarge())
        {
            ToolTipText = "時分秒を 2 倍の大きさの文字で出す（日付は右に小さく出す）",
        };
        var clockAnalogItem = new ToolStripMenuItem("　アナログ時計で表示（6 行）", null, (_, _) => ToggleClockAnalog())
        {
            ToolTipText = "四角いアナログ時計と右側の 2 段年月日で出す（高さ 6 行分）",
        };
        int clockIndex = rowsMenu.DropDownItems.IndexOf(_rowItems[OverlayRows.Clock]);
        rowsMenu.DropDownItems.Insert(clockIndex + 1, clockLargeItem);
        rowsMenu.DropDownItems.Insert(clockIndex + 2, clockAnalogItem);
        rowsMenu.DropDownOpening += (_, _) =>
        {
            bool enabled = _settings.ShowClock || _settings.ClockInCompact;
            var style = _settings.GetClockStyle();
            clockLargeItem.Checked = style == ClockStyle.Large;
            clockLargeItem.Enabled = enabled;
            clockAnalogItem.Checked = style == ClockStyle.Analog;
            clockAnalogItem.Enabled = enabled;
        };
        _clockLargeItem = clockLargeItem;
        _clockAnalogItem = clockAnalogItem;

        UpdateRowItems();
        rowsMenu.DropDownOpening += (_, _) => RebuildIoItems(rowsMenu);
        // 項目を選んでもメニューを閉じない（続けて切り替えられるように）
        rowsMenu.DropDown.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
            {
                e.Cancel = true;
            }
        };

        _countdown = new CountdownTimer(TimeSpan.FromSeconds(settings.TimerSeconds));
        _countdownTick.Tick += (_, _) => TickCountdown();
        _timerSoundTick.Tick += (_, _) => RepeatTimerSound();
        _showTimerItem = new ToolStripMenuItem("タイマーを表示", null, (_, _) => ToggleTimer());
        _timerLargeItem = new ToolStripMenuItem("　タイマーを大きく表示（2 倍の文字）", null, (_, _) => ToggleTimerLarge());
        rowsMenu.DropDownItems.Insert(rowsMenu.DropDownItems.IndexOf(clockAnalogItem) + 1, _showTimerItem);
        rowsMenu.DropDownItems.Insert(rowsMenu.DropDownItems.IndexOf(_showTimerItem) + 1, _timerLargeItem);
        rowsMenu.DropDownOpening += (_, _) => UpdateTimerItems();
        var quickMenu = new ToolStripMenuItem("簡易タイマー");
        foreach (int min in QuickTimerMinutes)
        {
            quickMenu.DropDownItems.Add(new ToolStripMenuItem($"{min} 分", null, (_, _) => StartQuickTimer(min)));
        }

        var modeMenu = new ToolStripMenuItem("表示モード");
        foreach (var (mode, label) in new[]
                 {
                     (DisplayMode.Compact, "最小表示（CPU・MEM）"),
                     (DisplayMode.Selected, "選択項目表示"),
                     (DisplayMode.TimerOnly, "タイマーフォーカス"),
                 })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => SetDisplayMode(mode))
            {
                ToolTipText = "オーバーレイのダブルクリックでも切り替えられる",
            };
            _modeItems[mode] = item;
            modeMenu.DropDownItems.Add(item);
        }

        var clockInCompactItem = new ToolStripMenuItem("最小表示に時刻を含める", null, (_, _) => ToggleClockInCompact())
        {
            ToolTipText = "最小表示（CPU・MEM）の上に時刻の行を足す",
        };
        modeMenu.DropDownItems.Add(new ToolStripSeparator());
        var hoverExpandItem = new ToolStripMenuItem("最小表示にマウスを乗せると広げる", null, (_, _) => ToggleHoverExpand())
        {
            ToolTipText = "オフにすると、マウスを乗せても最小表示のまま",
        };
        modeMenu.DropDownItems.Add(clockInCompactItem);
        modeMenu.DropDownItems.Add(hoverExpandItem);
        modeMenu.DropDownOpening += (_, _) =>
        {
            clockInCompactItem.Checked = _settings.ClockInCompact;
            hoverExpandItem.Checked = _settings.HoverExpand;
        };

        UpdateModeItems();

        var menu = new ContextMenuStrip();
        _memoItem = new ToolStripMenuItem("メモ欄を表示", null, (_, _) => ToggleMemo())
        {
            ToolTipText = "オーバーレイのトリプルクリックでも出し入れできる",
        };
        menu.Items.Add(_overlayItem);
        menu.Items.Add(_memoItem);
        menu.Items.Add(modeMenu);
        menu.Items.Add(quickMenu);
        var themes = new ToolStripMenuItem("オーバーレイのテーマ");
        foreach (var (theme, label) in new[]
                 {
                     (OverlayTheme.Classic, "標準"),
                     (OverlayTheme.SciFi, "SF モニター"),
                     (OverlayTheme.Cyberpunk, "サイバーパンク"),
                 })
        {
            var choice = new ToolStripMenuItem(label, null, (_, _) => SetTheme(theme));
            themes.DropDownOpening += (_, _) => choice.Checked = _settings.GetTheme() == theme;
            themes.DropDownItems.Add(choice);
        }
        menu.Items.Add(themes);
        menu.Items.Add(rowsMenu);
        menu.Items.Add("ComfyUI を開く", null, (_, _) => OpenUrl(_settings.BaseUrl));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(BuildChoiceMenu("更新間隔", PollChoicesSec, () => _settings.PollIntervalMs / 1000.0, SetPollInterval));
        var slideMenu = BuildChoiceMenu("プレビュー切替間隔", SlideChoicesSec, () => _settings.PreviewIntervalSec, SetSlideInterval);
        var stopAtLastItem = new ToolStripMenuItem("最終画像で停止", null, (_, _) => ToggleSlideStopAtLast())
        {
            ToolTipText = "プレビューが一巡したら、最後の画像で止める（切替間隔は止まるまでの間隔として使う）",
        };
        slideMenu.DropDownItems.Add(new ToolStripSeparator());
        slideMenu.DropDownItems.Add(stopAtLastItem);
        slideMenu.DropDownOpening += (_, _) => stopAtLastItem.Checked = _settings.PreviewStopAtLast;
        menu.Items.Add(slideMenu);
        menu.Items.Add(new ToolStripSeparator());
        _coolDownItem = new ToolStripMenuItem("GPU 冷却完了を通知", null, (_, _) => ToggleCoolDownNotify())
        {
            Checked = settings.NotifyOnCoolDown,
        };
        UpdateCoolDownTooltip();
        menu.Items.Add(_coolDownItem);
        menu.Items.Add(BuildRemindMenu());
        var soundMenu = new ToolStripMenuItem("通知音");
        soundMenu.DropDownItems.Add(BuildSoundMenu("キュー完了", () => _settings.SoundQueueDone, v => _settings.SoundQueueDone = v));
        soundMenu.DropDownItems.Add(BuildSoundMenu("GPU 冷却完了", () => _settings.SoundCoolDown, v => _settings.SoundCoolDown = v));
        soundMenu.DropDownItems.Add(BuildSoundMenu("冷却完了の再通知", () => _settings.SoundCoolDownRemind, v => _settings.SoundCoolDownRemind = v));
        soundMenu.DropDownItems.Add(BuildSoundMenu("タイマー完了", () => _settings.SoundTimerDone, v => _settings.SoundTimerDone = v));
        menu.Items.Add(soundMenu);
        menu.Items.Add(BuildVisualAlertMenu());
        _memoConfirmItem = new ToolStripMenuItem("メモの全消去を確認する", null, (_, _) => ToggleMemoConfirm())
        {
            Checked = settings.ConfirmMemoClear,
            ToolTipText = "メモ欄のゴミ箱のボタンを押したとき、消してよいかを確かめる",
        };
        menu.Items.Add(_memoConfirmItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add("設定ファイルを開く", null, (_, _) => OpenUrl(AppSettings.FilePath));
        menu.Items.Add(new ToolStripSeparator());
        // 版（Issue #16）。押しても何もしないので無効にして出す
        menu.Items.Add(new ToolStripMenuItem(AppVersion.Display) { Enabled = false });
        menu.Items.Add("終了", null, (_, _) =>
        {
            _exitReason = "メニューの「終了」";
            ExitThread();
        });
        menu.Opening += (_, _) =>
        {
            _startupItem.Checked = SafeIsStartupEnabled();
            UpdateTimerItems();
        };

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
                DismissNotificationSound();
                ToggleOverlay();
            }
        };
        SetTrayIcon(null);

        _overlay = new OverlayForm(settings, menu);
        _overlay.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) DismissNotificationSound();
        };
        _overlay.LocationCommitted += (_, p) =>
        {
            _settings.OverlayX = p.X;
            _settings.OverlayY = p.Y;
            _settings.Save();
        };
        _overlay.OpacityCommitted += (_, o) =>
        {
            _settings.OverlayOpacity = o;
            _settings.Save();
            _memo?.SetOpacity(o); // メモ欄もオーバーレイと同じ透過度にする
        };
        _overlay.DisplayModeToggleRequested += (_, _) => SetDisplayMode(_settings.GetMode() == DisplayMode.TimerOnly
            ? OverlayMode.Parse(_settings.FocusReturnMode)
            : OverlayMode.Toggle(_settings.GetMode()));
        _overlay.MemoToggleRequested += (_, _) => ToggleMemo();
        _memo = new MemoForm(_overlay, settings.MemoHeight, settings.OverlayOpacity, settings.OverlayScale, settings.MemoMarkdown) { ConfirmClear = settings.ConfirmMemoClear };
        _memo.SetTheme(settings.GetTheme());
        _memo.HeightCommitted += (_, h) =>
        {
            _settings.MemoHeight = h;
            _settings.Save();
        };
        _memo.VisibleChanged += (_, _) => _memoItem.Checked = _memo.Visible;
        _overlay.SetHoverCompanion(_memo);
        _desktopShortcut = new ShowDesktopShortcut(_overlay, ToggleDesktopVisibility);
        _overlay.TimerButtonPressed += (_, e) => OnTimerButton(e.Button, e.Steps);
        _overlay.TimerFlashExpired += (_, _) => ClearTimerSound();
        _overlay.TimerResetOnClick = ResetElapsedTimerOnClick;
        _overlay.WidthCommitted += (_, chars) =>
        {
            _settings.OverlayWidthChars = chars;
            _settings.Save();
        };
        _overlay.ScaleCommitted += (_, s) =>
        {
            _settings.OverlayScale = s;
            _memo?.SetScale(s); // メモ欄の文字もオーバーレイと同じ倍率にする
            _settings.Save();
        };
        PushTimerView();
        _overlay.UpdateView(null, null, null, _gpu.Read(), settings.TempWarnC,
            settings.NotifyOnCoolDown ? settings.CoolDownTempC : null, false, DateTimeOffset.Now,
            _sys.Read(), settings.GetVisibleRows());
        // 自動起動でも手動の起動と同じく、保存済みの OverlayVisible に従って出す（以前は自動起動だとトレイに入るだけだった。Issue #30）
        if (launchedAtStartup && settings.OverlayX is int sx && settings.OverlayY is int sy)
        {
            _overlay.HoldSavedLocation(new Point(sx, sy)); // Show の前に呼ぶ（表示時の KeepOnScreen で位置を保存させない）
        }

        if (settings.OverlayVisible)
        {
            _overlay.Show();
        }

        AppLog.Write($"overlay: {(launchedAtStartup ? "自動起動" : "起動")}で{(_overlay.Visible ? "表示" : "非表示（OverlayVisible=false）")}"
            + $"（位置 {_overlay.Location.X},{_overlay.Location.Y}）");

        _overlayItem.Checked = _overlay.Visible;

        // メモ帳などで settings.json を保存したら、再起動しなくてもすぐに反映する
        _settingsWatcher = new SettingsWatcher();
        _settingsWatcher.Reloaded += (_, next) => ApplySettings(next);

        _timer = new System.Windows.Forms.Timer { Interval = settings.PollIntervalMs };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        InitClockAlarm();
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        if (_polling)
        {
            // 前回の ComfyUI への問い合わせがまだ終わっていない（未接続で接続拒否を待っている・生成中で応答が遅いなど）。
            // GPU・CPU などローカルの値だけ読み直して出す。問い合わせを待つと、表示の更新が応答時間まで遅れる
            RefreshLocalView();
            return;
        }

        _polling = true;
        try
        {
            int? queue = await _comfy.GetQueueRemainingAsync();
            if (queue > 0) _overlay.ClearExternalAlert();

            // max_items=1 なので応答は小さい。未接続中は直前の値を表示し続ける
            if (queue is not null)
            {
                _lastRun = await _comfy.GetLastRunAsync();
                if (_lastRun is null && _previewPromptId is not null)
                {
                    // 履歴が消された
                    _previewPromptId = null;
                    _overlay.SetPreviewImages([], "No image", null);
                }
            }

            var (gpu, sys, io) = ReadLocal();
            var done = _tracker.Update(queue, DateTime.Now);
            var eta = _eta.Update(queue, _lastRun, DateTimeOffset.Now);
            if (!_cooldownResumeChecked && queue is not null && gpu is not null && _lastRun is not null)
            {
                _cooldownResumeChecked = true;
                if (_settings.NotifyOnCoolDown && _cool.ResumeAfterRestart(queue, _lastRun.EndedAt, gpu.Value.TempC,
                        _settings.CoolDownTempC, DateTimeOffset.Now, CoolDownResumeWindow))
                {
                    AppLog.Write("cooldown: 起動前に終わったキューの冷却待ちを引き継いだ");
                }
            }

            var cooled = _settings.NotifyOnCoolDown
                ? _cool.Update(done, queue, gpu?.TempC, _settings.CoolDownTempC, DateTime.Now)
                : null;
            var remindAfter = _settings.NotifyOnCoolDown ? TimeSpan.FromMinutes(_settings.CoolDownRemindMin) : TimeSpan.Zero;
            var remind = _coolRemind.Update(cooled, done, queue, remindAfter, DateTime.Now);
            var remindIn = _coolRemind.Remaining(remindAfter, DateTime.Now);
            int? coolThresholdC = _settings.NotifyOnCoolDown ? _settings.CoolDownTempC : null;
            bool coolWaiting = _settings.NotifyOnCoolDown && _cool.IsWaiting;
            if (coolWaiting != _loggedCoolWaiting)
            {
                AppLog.Write(coolWaiting
                    ? $"cooldown wait start: {gpu?.TempC.ToString() ?? "?"}°C, {_settings.CoolDownTempC}°C 未満で通知"
                    : "cooldown wait end");
                _loggedCoolWaiting = coolWaiting;
            }

            if (_settings.PreviewEnabled && !_previewLoading && _lastRun is { } run && run.PromptId != _previewPromptId)
            {
                _ = LoadPreviewAsync(run); // 待たない。ステータス表示の更新を画像の読み込みで遅らせない
            }

            _shownComfy = new ComfyView(queue, eta, coolThresholdC, coolWaiting);
            ShowView(_shownComfy.Value, gpu, sys, io, remindIn);

            if (queue != _lastLoggedQueue)
            {
                string from = _lastLoggedQueue == -1 ? "起動" : _lastLoggedQueue?.ToString() ?? "未接続";
                AppLog.Write($"queue {from} -> {(queue?.ToString() ?? "未接続")}");
                _lastLoggedQueue = queue;
            }

            Notify(done, cooled);
            PulseFor(done, cooled, remind is not null);
            if (remind is TimeSpan sinceCooled)
            {
                NotifyCoolDownRemind(sinceCooled, gpu?.TempC);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"poll error: {ex}");
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>ComfyUI から最後に取れた結果のうち、表示に使う分。ローカルの値だけ読み直すときに使い回す。</summary>
    private readonly record struct ComfyView(int? Queue, EtaInfo? Eta, int? CoolThresholdC, bool CoolWaiting);

    private ComfyView? _shownComfy; // 最初の問い合わせが終わるまでは null（「Offline」と誤って出さない）

    /// <summary>GPU・CPU・メモリ・ディスク・ネットワークを読む。ディスクは表示するものだけに絞る。</summary>
    private (GpuSnapshot? Gpu, SystemSnapshot Sys, IoSnapshot Io) ReadLocal()
    {
        var gpu = _gpu.Read();
        var sys = _sys.Read();
        _lastIo = _io.Read();
        var shownDisks = _settings.ShowDisks.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (gpu, sys, _lastIo with { Disks = [.. _lastIo.Disks.Where(d => shownDisks.Contains(d.Key))] });
    }

    private void ShowView(ComfyView comfy, GpuSnapshot? gpu, SystemSnapshot sys, IoSnapshot io, TimeSpan? remindIn)
    {
        _overlay.UpdateView(comfy.Queue, _lastRun, comfy.Eta, gpu, _settings.TempWarnC, comfy.CoolThresholdC, comfy.CoolWaiting,
            DateTimeOffset.Now, sys, _settings.GetVisibleRows(), io, remindIn);
        SetTrayIcon(comfy.Queue);
        _tray.Text = Truncate(BuildTooltip(comfy.Queue, _lastRun, comfy.Eta, gpu, sys, _settings.ShowCpu, _settings.ShowMem), 127);
    }

    /// <summary>ComfyUI の値は前回のまま、ローカルの値だけ読み直して表示する。通知や追跡の状態は変えない。</summary>
    private void RefreshLocalView()
    {
        if (_shownComfy is not ComfyView comfy)
        {
            return;
        }

        try
        {
            var (gpu, sys, io) = ReadLocal();
            var remindAfter = _settings.NotifyOnCoolDown ? TimeSpan.FromMinutes(_settings.CoolDownRemindMin) : TimeSpan.Zero;
            ShowView(comfy, gpu, sys, io, _coolRemind.Remaining(remindAfter, DateTime.Now));
        }
        catch (Exception ex)
        {
            AppLog.Write($"refresh error: {ex}");
        }
    }

    /// <summary>直近のプロンプトの画像を縮小して読み込み、オーバーレイに渡す。UI スレッドから呼ぶ。</summary>
    private async Task LoadPreviewAsync(LastRunInfo run)
    {
        _previewLoading = true;
        _previewPromptId = run.PromptId;
        var loaded = new List<PreviewItem>();
        try
        {
            if (run.Images.Count > 0)
            {
                _overlay.SetPreviewMessage("Loading…");
            }

            foreach (var img in run.Images.Take(_settings.PreviewMaxImages))
            {
                // 生成直後にユーザーが削除していることもある。取れなかった画像（404 など）は飛ばす
                var bmp = await _comfy.GetThumbnailAsync(img, PreviewMaxSide, _shutdown.Token);
                if (bmp is not null)
                {
                    loaded.Add(new PreviewItem(img, bmp));
                }
            }

            if (_shutdown.IsCancellationRequested || !_settings.PreviewEnabled || _previewPromptId != run.PromptId)
            {
                loaded.ForEach(b => b.Dispose()); // 途中で OFF / 終了 / 履歴削除された
                return;
            }

            string empty = run.Images.Count == 0 ? "No image" : "Image unavailable";
            _overlay.SetPreviewImages(loaded, empty, img => _comfy.ImageExistsAsync(img, _shutdown.Token));
        }
        catch (Exception ex)
        {
            loaded.ForEach(b => b.Dispose());
            Debug.WriteLine(ex);
        }
        finally
        {
            _previewLoading = false;
        }
    }

    private static readonly double[] PollChoicesSec = [0.25, 0.5, 1, 2, 5, 10];
    private static readonly double[] SlideChoicesSec = [1, 2, 3, 5, 10, 30];

    /// <summary>
    /// 秒数を選ぶサブメニュー。開くたびに現在値にチェックを付け直す。
    /// 候補にない値も settings.json で指定でき、そのときはどれにもチェックが付かない。
    /// </summary>
    private static ToolStripMenuItem BuildChoiceMenu(string title, double[] choices, Func<double> current, Action<double> apply)
    {
        var parent = new ToolStripMenuItem(title);
        foreach (double sec in choices)
        {
            var item = new ToolStripMenuItem($"{sec:0.##} 秒") { Tag = sec };
            item.Click += (_, _) => apply(sec);
            parent.DropDownItems.Add(item);
        }

        parent.DropDownOpening += (_, _) =>
        {
            double cur = current();
            // 呼び出し側が秒数以外の項目（区切り線など）を足すことがあるので、秒数の項目だけを見る
            foreach (var item in parent.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (item.Tag is double sec)
                {
                    item.Checked = Math.Abs(sec - cur) < 0.001;
                }
            }
        };
        return parent;
    }

    private static readonly int[] RemindChoicesMin = [1, 3, 5, 10];

    /// <summary>
    /// 冷却完了の再通知の分数を選ぶサブメニュー。0（オフ）と候補の分数から選ぶ。
    /// 候補にない値も settings.json で指定でき、そのときはどれにもチェックが付かない。
    /// </summary>
    private ToolStripMenuItem BuildRemindMenu()
    {
        var parent = new ToolStripMenuItem("冷却完了の再通知")
        {
            ToolTipText = "冷却完了を通知した後、キューが空のまま指定の分数が過ぎたら、もう一度だけ通知する",
        };
        foreach (int min in (int[])[0, .. RemindChoicesMin])
        {
            var item = new ToolStripMenuItem(min == 0 ? "オフ" : $"{min} 分後") { Tag = min };
            item.Click += (_, _) => SetCoolDownRemind(min);
            parent.DropDownItems.Add(item);
        }

        parent.DropDownOpening += (_, _) =>
        {
            foreach (var item in parent.DropDownItems.OfType<ToolStripMenuItem>())
            {
                item.Checked = (int)item.Tag! == _settings.CoolDownRemindMin;
            }
        };
        return parent;
    }

    /// <summary>
    /// 1 つの通知の音を選ぶサブメニュー。選ぶと保存し、その音を 1 回鳴らして試聴できるようにする。
    /// 候補にないファイル（settings.json で指定・「ファイルを選ぶ」）は、「ファイルを選ぶ」の項目にチェックと名前を出す。
    /// </summary>
    private ToolStripMenuItem BuildSoundMenu(string title, Func<string> current, Action<string> set)
    {
        var parent = new ToolStripMenuItem(title);
        void Choose(string value)
        {
            set(value);
            _settings.Save();
            UpdateTimerSound();
            if (NotificationSound.Resolve(value, NotificationSound.MediaDirectory, File.Exists).File is string file)
            {
                NotificationSound.Play(file);
            }
        }

        ToolStripMenuItem Item(string value)
        {
            var item = new ToolStripMenuItem(NotificationSound.DisplayName(value)) { Tag = value };
            item.Click += (_, _) => Choose(value);
            return item;
        }

        parent.DropDownItems.Add(Item(NotificationSound.WindowsDefault));
        parent.DropDownItems.Add(Item(NotificationSound.None));
        parent.DropDownItems.Add(new ToolStripSeparator());
        foreach (string name in NotificationSound.Presets.Where(n => File.Exists(Path.Combine(NotificationSound.MediaDirectory, n))))
        {
            parent.DropDownItems.Add(Item(name));
        }

        parent.DropDownItems.Add(new ToolStripSeparator());
        var fileItem = new ToolStripMenuItem("ファイルを選ぶ…");
        fileItem.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = $"{title}の通知音",
                Filter = "WAV ファイル (*.wav)|*.wav",
                InitialDirectory = NotificationSound.MediaDirectory,
            };
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                Choose(dlg.FileName);
            }
        };
        parent.DropDownItems.Add(fileItem);

        parent.DropDownOpening += (_, _) =>
        {
            string cur = current();
            bool matched = false;
            foreach (var item in parent.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (item.Tag is string v)
                {
                    item.Checked = string.Equals(v, cur, StringComparison.OrdinalIgnoreCase);
                    matched |= item.Checked;
                }
            }

            fileItem.Checked = !matched;
            fileItem.Text = matched ? "ファイルを選ぶ…" : $"ファイルを選ぶ…（{NotificationSound.DisplayName(cur)}）";
        };
        return parent;
    }

    private void SetCoolDownRemind(int min)
    {
        _settings.CoolDownRemindMin = min;
        _settings.Save(); // 待っている再通知は、次のポーリングで新しい分数で判定する（冷却完了の時刻から数える）
    }

    private void SetPollInterval(double sec)
    {
        int ms = (int)Math.Round(sec * 1000);
        _settings.PollIntervalMs = ms;
        _settings.Save();
        _timer.Interval = ms;
        _overlay.SetPollInterval(ms);
    }

    private void SetSlideInterval(double sec)
    {
        _settings.PreviewIntervalSec = sec;
        _settings.Save();
        _overlay.SetSlideInterval(sec);
    }

    private void ToggleClockLarge() => SetClockStyle(_settings.GetClockStyle() == ClockStyle.Large ? ClockStyle.Normal : ClockStyle.Large);

    private void ToggleClockAnalog() => SetClockStyle(_settings.GetClockStyle() == ClockStyle.Analog ? ClockStyle.Normal : ClockStyle.Analog);

    private void SetClockStyle(ClockStyle style)
    {
        _settings.SetClockStyle(style);
        _settings.Save();
        _clockLargeItem.Checked = style == ClockStyle.Large;
        _clockAnalogItem.Checked = style == ClockStyle.Analog;
        _overlay.SetClockStyle(style);
    }

    private void ToggleClockInCompact()
    {
        _settings.ClockInCompact = !_settings.ClockInCompact;
        _settings.Save();
        _overlay.SetClockInCompact(_settings.ClockInCompact);
    }

    private void ToggleHoverExpand()
    {
        _settings.HoverExpand = !_settings.HoverExpand;
        _settings.Save();
        _overlay.SetHoverExpand(_settings.HoverExpand);
    }

    private void ToggleSlideStopAtLast()
    {
        _settings.PreviewStopAtLast = !_settings.PreviewStopAtLast;
        _settings.Save();
        _overlay.SetSlideStopAtLast(_settings.PreviewStopAtLast);
    }

    /// <summary>
    /// 完了と冷却完了の通知を出す。同じポーリングで両方起きた（完了した時点ですでに冷えていた）ときは 1 回にまとめる。
    /// 通知を続けて出すと、後の通知で前の通知が消えるため。
    /// </summary>
    private void Notify(QueueCompletion? done, CoolDownReady? cooled)
    {
        bool showDone = done is not null && _settings.NotifyOnQueueDone;
        if (cooled is not null)
        {
            AppLog.Write($"notify cooldown: {cooled.TempAtDrain?.ToString() ?? "?"} -> {cooled.TempC}°C / {Format.Countdown(cooled.WaitedSinceDrain)}");
        }

        if (showDone)
        {
            AppLog.Write($"notify: {done!.PromptCount} 件 / {Format.Duration(done.Elapsed)}");
            string text = $"{done.PromptCount} 件 / 合計 {Format.Duration(done.Elapsed)} / 最後 {Format.LastRun(_lastRun)}";
            if (cooled is null && _settings.NotifyOnCoolDown && _cool.IsWaiting)
            {
                text += $"\nGPU が {_settings.CoolDownTempC}°C を下回ったら、もう一度通知する";
            }
            else if (cooled is not null)
            {
                text += $"\nGPU {cooled.TempC}°C：冷えているので、次のキューを入れられる";
            }

            // 完了と冷却完了をまとめて出すときも、完了の通知音を使う
            BalloonNotifier.Show(_tray, 5000, "ComfyUI キュー完了", text,
                _lastRun?.Status == "error" ? ToolTipIcon.Warning : ToolTipIcon.Info, _settings.SoundQueueDone);
        }
        else if (cooled is not null)
        {
            string from = cooled.TempAtDrain is uint t0 ? $"{t0}°C → " : "";
            BalloonNotifier.Show(_tray, 5000, "GPU 冷却完了",
                $"{from}{cooled.TempC}°C（キュー完了から {Format.Countdown(cooled.WaitedSinceDrain)}）\n次のキューを入れられる",
                ToolTipIcon.Info, _settings.SoundCoolDown);
        }
    }

    /// <summary>冷却完了から CoolDownRemindMin 分、キューが空のままだったときの再通知。</summary>
    private void NotifyCoolDownRemind(TimeSpan sinceCooled, uint? tempC)
    {
        AppLog.Write($"notify cooldown remind: {Format.Countdown(sinceCooled)} / {tempC?.ToString() ?? "?"}°C");
        string temp = tempC is uint t ? $"GPU {t}°C / " : "";
        BalloonNotifier.Show(_tray, 5000, "GPU 冷却完了（再通知）",
            $"{temp}冷却完了から {Format.Countdown(sinceCooled)}、キューは空のまま\n次のキューを入れられる",
            ToolTipIcon.Info, _settings.SoundCoolDownRemind);
    }

    // 何度で通知するかが分かるよう、項目名にも温度を出す
    private void UpdateCoolDownTooltip()
    {
        _coolDownItem.Text = $"GPU 冷却完了を通知（{_settings.CoolDownTempC}°C 未満）";
        _coolDownItem.ToolTipText = $"キュー完了後、GPU 温度が {_settings.CoolDownTempC}°C を下回ったら通知する。温度は settings.json の CoolDownTempC で変えられる";
    }

    /// <summary>行の表示を切り替えて保存し、すぐに描き直す。</summary>
    private void ToggleRow(OverlayRows row)
    {
        bool show = !_settings.IsRowVisible(row);
        if (!show && !OverlayRowSet.CanHide(_settings.GetVisibleRows(), row))
        {
            return; // 最後の 1 行（項目は無効にしてあるので、通常はここに来ない）
        }

        _settings.SetRowVisible(row, show);
        _settings.Save();
        UpdateRowItems();
        if (row == OverlayRows.Preview)
        {
            _previewPromptId = null; // ON に戻したとき、次のポーリングで読み直す
            _overlay.SetPreviewEnabled(show);
        }

        _ = PollAsync();
    }

    /// <summary>チェックを設定に合わせる。残り 1 行の項目は、オフにできないよう無効にする。</summary>
    private void UpdateRowItems()
    {
        var visible = _settings.GetVisibleRows();
        foreach (var (row, item) in _rowItems)
        {
            item.Checked = visible.HasFlag(row);
            item.Enabled = OverlayRowSet.CanHide(visible, row);
        }
    }

    private void SetTheme(OverlayTheme theme)
    {
        if (_settings.GetTheme() == theme) return;
        _settings.Theme = theme.ToString();
        _overlay.SetTheme(theme);
        _memo.SetTheme(theme);
        _settings.Save();
    }

    private void SetDisplayMode(DisplayMode mode)
    {
        if (_settings.GetMode() != mode)
        {
            if (mode == DisplayMode.TimerOnly)
            {
                _settings.FocusReturnMode = _settings.GetMode().ToString();
            }

            _settings.SetMode(mode);
            _settings.Save();
            AppLog.Write($"overlay: 表示モード {mode}");
        }

        UpdateModeItems();
        _overlay.SetDisplayMode(mode);
    }

    private void UpdateModeItems()
    {
        foreach (var (mode, item) in _modeItems)
        {
            item.Checked = _settings.GetMode() == mode;
        }
    }

    /// <summary>
    /// 「表示する項目」の末尾に、今つながっている物理ディスクと通信量の項目を並べ直す（開くたびに作り直す。
    /// USB のディスクなどは抜き差しで増減するため）。外したディスクの設定は残すので、つなぎ直せばまた出る。
    /// </summary>
    private void RebuildIoItems(ToolStripMenuItem rowsMenu)
    {
        foreach (var old in _ioItems)
        {
            rowsMenu.DropDownItems.Remove(old);
            old.Dispose();
        }

        _ioItems.Clear();
        _ioItems.Add(new ToolStripSeparator());
        foreach (var disk in _lastIo.Disks)
        {
            string key = disk.Key;
            _ioItems.Add(new ToolStripMenuItem($"ディスク {disk.Label}（{key}）", null, (_, _) => ToggleDisk(key))
            {
                Checked = _settings.ShowDisks.Contains(key, StringComparer.OrdinalIgnoreCase),
            });
        }

        if (_lastIo.Disks.Count == 0)
        {
            _ioItems.Add(new ToolStripMenuItem("ディスク（取得できない）") { Enabled = false });
        }

        string adapter = _lastIo.Net?.Name ?? "アダプタ未検出";
        _ioItems.Add(new ToolStripMenuItem($"通信量（{adapter}）", null, (_, _) => ToggleNetwork())
        {
            Checked = _settings.ShowNetwork,
            ToolTipText = "既定の通信経路のアダプタを自動で選ぶ。settings.json の NetworkAdapter で固定できる",
        });
        foreach (var item in _ioItems)
        {
            rowsMenu.DropDownItems.Add(item);
        }
    }

    private void ToggleDisk(string key)
    {
        bool shown = _settings.ShowDisks.Contains(key, StringComparer.OrdinalIgnoreCase);
        _settings.ShowDisks = shown
            ? [.. _settings.ShowDisks.Where(k => !string.Equals(k, key, StringComparison.OrdinalIgnoreCase))]
            : [.. _settings.ShowDisks, key];
        _settings.Save();
        foreach (var item in _ioItems.OfType<ToolStripMenuItem>())
        {
            if (item.Text?.EndsWith($"（{key}）", StringComparison.Ordinal) == true)
            {
                item.Checked = !shown;
            }
        }

        _ = PollAsync();
    }

    private void ToggleNetwork()
    {
        _settings.ShowNetwork = !_settings.ShowNetwork;
        _settings.Save();
        foreach (var item in _ioItems.OfType<ToolStripMenuItem>())
        {
            if (item.Text?.StartsWith("通信量", StringComparison.Ordinal) == true)
            {
                item.Checked = _settings.ShowNetwork;
            }
        }

        _ = PollAsync();
    }

    private void ToggleCoolDownNotify()
    {
        _settings.NotifyOnCoolDown = !_settings.NotifyOnCoolDown;
        _settings.Save();
        _coolDownItem.Checked = _settings.NotifyOnCoolDown;
        if (!_settings.NotifyOnCoolDown)
        {
            _cool.Cancel();
        }
    }

    /// <summary>
    /// 外部で編集された settings.json を反映する。値を写すだけで済む項目（しきい値・通知の ON/OFF など）は
    /// 次のポーリングから効く。タイマー・表示・接続先のように状態を持つものは、ここで作り直す・設定し直す。
    /// ここでは保存しない（ユーザーが書いた内容を上書きしないため）。
    /// </summary>
    private void ApplySettings(AppSettings next)
    {
        var old = _settings.Clone();
        _settings.CopyFrom(next);
        _overlay.SetTheme(_settings.GetTheme());
        _memo.SetTheme(_settings.GetTheme());

        _timer.Interval = _settings.PollIntervalMs;
        _overlay.SetPollInterval(_settings.PollIntervalMs);
        _overlay.SetSlideInterval(_settings.PreviewIntervalSec);
        _overlay.SetSlideStopAtLast(_settings.PreviewStopAtLast);
        _overlay.SetClockStyle(_settings.GetClockStyle());
        _overlay.SetClockInCompact(_settings.ClockInCompact);
        _overlay.SetOpacity(_settings.OverlayOpacity);
        _overlay.SetDisplayMode(_settings.GetMode(), commitScale: false);
        _overlay.SetScale(_settings.OverlayScale);
        _overlay.SetWidthChars(_settings.OverlayWidthChars);
        _overlay.SetTempBarRange(_settings.TempBarMinC, _settings.TempBarMaxC);
        if (_settings.OverlayX is int x && _settings.OverlayY is int y)
        {
            _overlay.MoveTo(new Point(x, y));
        }

        if (old.PreviewEnabled != _settings.PreviewEnabled)
        {
            _previewPromptId = null;
            _overlay.SetPreviewEnabled(_settings.PreviewEnabled);
        }

        if (old.OverlayVisible != _settings.OverlayVisible)
        {
            _desktopVisibility.Restore();
            if (_settings.OverlayVisible)
            {
                _overlay.Show();
            }
            else
            {
                _overlay.Hide();
            }

            _overlayItem.Checked = _overlay.Visible;
        }

        _overlay.SetHoverDelay(_settings.HoverDelayMs);
        _overlay.SetHoverExpand(_settings.HoverExpand);
        ApplyTimerSettings(old);
        ApplyClockAlarmSettings(old);
        _memo.SetPreferredHeight(_settings.MemoHeight);
        _memo.SetOpacity(_settings.OverlayOpacity);
        _memo.SetScale(_settings.OverlayScale);
        _memo.ConfirmClear = _settings.ConfirmMemoClear;
        _memoConfirmItem.Checked = _settings.ConfirmMemoClear;
        _io.SetAdapter(_settings.NetworkAdapter);
        UpdateModeItems();
        UpdateRowItems(); // 行の出し入れは最後の PollAsync で反映される
        _coolDownItem.Checked = _settings.NotifyOnCoolDown;
        UpdateCoolDownTooltip();
        if (!_settings.NotifyOnCoolDown)
        {
            _cool.Cancel();
        }

        if (old.BaseUrl != _settings.BaseUrl)
        {
            var oldClient = _comfy;
            _comfy = new ComfyClient(_settings.BaseUrl);
            _previewPromptId = null;
            // 実行中の要求が終わるのを待ってから破棄する（すぐ破棄すると ObjectDisposedException になる）
            _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => oldClient.Dispose(), TaskScheduler.Default);
        }

        if (old.GpuIndex != _settings.GpuIndex)
        {
            var oldGpu = _gpu;
            _gpu = new NvmlGpuMonitor(_settings.GpuIndex);
            oldGpu.Dispose(); // NVML の呼び出しは UI スレッドだけなので、すぐ破棄してよい
        }

        AppLog.Write($"settings reloaded: {DescribeChanges(old, _settings)}");
        _ = PollAsync(); // 表示をすぐ更新する
    }

    /// <summary>変わった項目を「名前 旧 -> 新」で並べる。反映されたかをログで確かめられるようにする。</summary>
    internal static string DescribeChanges(AppSettings before, AppSettings after)
    {
        var changes = typeof(AppSettings).GetProperties()
            .Where(p => p.CanRead && p.CanWrite && Show(p.GetValue(before)) != Show(p.GetValue(after)))
            .Select(p => $"{p.Name} {Show(p.GetValue(before))} -> {Show(p.GetValue(after))}")
            .ToList();
        return changes.Count == 0 ? "変更なし" : string.Join(", ", changes);

        // 配列（ShowDisks）は参照ではなく中身で比べる
        static string Show(object? v) => v switch
        {
            null => "null",
            string s => s,
            System.Collections.IEnumerable e => "[" + string.Join(", ", e.Cast<object>()) + "]",
            _ => v.ToString() ?? "null",
        };
    }

    private static string BuildTooltip(int? queue, LastRunInfo? last, EtaInfo? eta, GpuSnapshot? gpu,
        SystemSnapshot sys, bool showCpu, bool showMem)
    {
        string q = queue is int n ? $"Queue {n}" : "ComfyUI: Offline";
        if (eta is not null)
        {
            q += $"  ETA {Format.Eta(eta)}";
        }
        else if (queue == 0 && last?.EndedAt is DateTimeOffset ended)
        {
            q += $"  {Format.SinceFinished(ended, DateTimeOffset.Now)}";
        }

        string g = gpu is GpuSnapshot s
            ? $"GPU {s.UtilPercent}% {s.TempC}°C\nVRAM {Format.Gb(s.MemUsed)}/{Format.Gb(s.MemTotal)}GB ({s.MemPercent:0}%)"
            : "GPU N/A";
        // 127 文字で切り詰めるので、優先度の低い CPU とメモリは最後に置く
        var extra = new List<string>(2);
        if (showCpu && sys.CpuPercent is double cpu)
        {
            extra.Add(sys.CpuGhz is double ghz ? $"CPU {cpu:0}% {ghz:0.0}GHz" : $"CPU {cpu:0}%");
        }

        if (showMem && sys.MemTotal > 0)
        {
            extra.Add($"MEM {Format.Gb(sys.MemUsed)}/{Format.Gb(sys.MemTotal)}GB ({sys.MemPercent:0}%)");
        }

        string tail = extra.Count > 0 ? "\n" + string.Join("  ", extra) : "";
        return $"{q}\nLast {Format.LastRun(last)}\n{g}{tail}";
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
        if (_desktopVisibility.Suspended)
        {
            var saved = _desktopVisibility.Restore()!.Value;
            SetDesktopVisibility(true, saved.Memo);
            return;
        }
        bool show = !_overlay.Visible;
        if (show)
        {
            _overlay.Show();
        }
        else
        {
            _overlay.Hide();
        }

        AppLog.Write(show ? "overlay: 表示" : "overlay: 非表示（トレイのクリックかメニュー）");
        _overlayItem.Checked = show;
        _settings.OverlayVisible = show;
        _settings.Save();
    }

    private void ToggleDesktopVisibility()
    {
        var target = _desktopVisibility.Toggle(_overlay.Visible, _memo.Visible);
        SetDesktopVisibility(target.Overlay, target.Memo);
    }

    private void SetDesktopVisibility(bool overlay, bool memo)
    {
        if (overlay && !_overlay.Visible) _overlay.Show();
        if (!overlay && _overlay.Visible) _overlay.Hide();
        if (memo && !_memo.Visible && _overlay.Visible) _memo.Toggle();
        if (!memo && _memo.Visible) _memo.Hide();
        _overlayItem.Checked = _overlay.Visible;
    }

    /// <summary>メモ欄を出し入れする。オーバーレイを隠しているときは、オーバーレイも出す（メモ欄はオーバーレイに付けて出すため）。</summary>
    private void ToggleMemo()
    {
        if (_desktopVisibility.Suspended)
        {
            _desktopVisibility.Restore();
            SetDesktopVisibility(true, true);
            return;
        }
        if (!_memo.Visible && !_overlay.Visible)
        {
            ToggleOverlay();
        }

        _memo.Toggle();
        AppLog.Write(_memo.Visible ? "memo: 表示" : "memo: 非表示");
    }

    private void ToggleMemoConfirm()
    {
        _settings.ConfirmMemoClear = !_settings.ConfirmMemoClear;
        _memo.ConfirmClear = _settings.ConfirmMemoClear;
        _memoConfirmItem.Checked = _settings.ConfirmMemoClear;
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

    private bool _exitStarted;

    protected override async void ExitThreadCore()
    {
        if (_exitStarted) return;
        _exitStarted = true;
        await _memo.CloseForExitAsync();
        AppLog.Write(_exitReason is not null
            ? $"exit requested: {_exitReason}"
            : $"exit requested: 理由不明 ({LifecycleLog.CallerSummary(1)})");
        _timer.Stop();
        DisposeClockAlarm();
        _countdownTick.Dispose();
        DismissNotificationSound();
        _timerSoundTick.Dispose();
        _desktopShortcut.Dispose();
        _settingsWatcher.Dispose();
        _shutdown.Cancel();
        _tray.Visible = false; // 先に消さないとトレイに残骸が残る
        _tray.Icon?.Dispose();
        _tray.Dispose();
        _overlay.Close();
        _gpu.Dispose();
        _sys.Dispose();
        _io.Dispose();
        _comfy.Dispose();
        _shutdown.Dispose();
        base.ExitThreadCore();
    }
}
