namespace ComfyMonitor;

/// <summary>
/// settings.json の変更を監視し、メモ帳などで保存された内容を UI スレッドで通知する。
/// ・FileSystemWatcher のイベントはスレッドプールで届き、1 回の保存で何度も来るので、UI スレッドに移してから
///   DebounceMs 待ってまとめて読む。
/// ・このアプリ自身の保存（AppSettings.LastWrittenJson と同じ内容）は無視する。無視しないと、保存→再読み込みを繰り返す。
/// ・書き込み途中で読めない（IOException）ときは少し待って読み直す。JSON が壊れているときは今の設定のまま。
/// </summary>
internal sealed class SettingsWatcher : IDisposable
{
    private const int DebounceMs = 300;
    private const int MaxRetries = 5;

    private readonly FileSystemWatcher _watcher;
    private readonly Control _invoker; // スレッドプールから UI スレッドへ移すためだけの、表示しないコントロール
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = DebounceMs };
    private int _retries;

    /// <summary>新しい設定が読めたとき（UI スレッドで呼ばれる）。</summary>
    public event EventHandler<AppSettings>? Reloaded;

    public SettingsWatcher()
    {
        _invoker = new Control();
        _invoker.CreateControl(); // ハンドルを作っておかないと BeginInvoke できない
        _ = _invoker.Handle;
        _debounce.Tick += (_, _) => ReadNow();

        Directory.CreateDirectory(AppSettings.Directory);
        _watcher = new FileSystemWatcher(AppSettings.Directory, Path.GetFileName(AppSettings.FilePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Renamed += OnFileEvent; // 一時ファイルに書いて置き換えるエディタ向け
        _watcher.EnableRaisingEvents = true;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (_invoker.IsDisposed)
        {
            return;
        }

        try
        {
            _invoker.BeginInvoke(() =>
            {
                _retries = 0;
                _debounce.Stop();
                _debounce.Start();
            });
        }
        catch (InvalidOperationException)
        {
            // 終了処理中
        }
    }

    private void ReadNow()
    {
        _debounce.Stop();
        string json;
        try
        {
            json = File.ReadAllText(AppSettings.FilePath);
        }
        catch (IOException)
        {
            if (++_retries <= MaxRetries)
            {
                _debounce.Start(); // エディタが書き込み中。少し待って読み直す
            }

            return;
        }
        catch (Exception ex)
        {
            AppLog.Write($"settings read error: {ex.Message}");
            return;
        }

        if (json == AppSettings.LastWrittenJson)
        {
            return; // 自分で保存した内容
        }

        if (AppSettings.Parse(json) is not { } next)
        {
            AppLog.Write("settings: JSON を読めないので、今の設定のまま");
            return;
        }

        Reloaded?.Invoke(this, next);
    }

    public void Dispose()
    {
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _debounce.Dispose();
        _invoker.Dispose();
    }
}
