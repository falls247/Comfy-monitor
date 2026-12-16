namespace ComfyMonitor;

/// <summary>
/// %APPDATA%\ComfyMonitor\monitor.log に追記する簡易ログ。通知の発火や例外を、後から追えるようにする。
/// 1MB を超えたら monitor.log.1 に回す（1 世代だけ残す）。書き込みに失敗しても本体の動作は止めない。
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 1024 * 1024;

    public static string FilePath => Path.Combine(AppSettings.Directory, "monitor.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Directory);
            var fi = new FileInfo(FilePath);
            if (fi.Exists && fi.Length > MaxBytes)
            {
                File.Move(FilePath, FilePath + ".1", overwrite: true);
            }

            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // ログは補助なので無視する
        }
    }
}
