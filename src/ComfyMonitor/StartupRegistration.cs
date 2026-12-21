using Microsoft.Win32;

namespace ComfyMonitor;

/// <summary>HKCU の Run キーで「Windows 起動時に開始」を切り替える（管理者権限不要）。</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ComfyMonitor";

    /// <summary>自動起動で立ち上がったことを示す引数。表示は手動の起動と同じで、サインイン直後の位置の保存を控えるのに使う。</summary>
    public const string StartupArg = "--startup";

    private static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    internal static string BuildCommand(string exePath) => $"\"{exePath}\" {StartupArg}";

    /// <summary>登録値の先頭の exe パスを取り出す（引数なしの古い形式にも対応）。</summary>
    internal static string? ParseExePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        string c = command.Trim();
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }

        int space = c.IndexOf(' ');
        return space < 0 ? c : c[..space];
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return string.Equals(ParseExePath(key?.GetValue(ValueName) as string), ExePath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>登録済みなら、最新の形式（引数付き）で書き直す。古い版で登録した値の移行用。</summary>
    public static void RefreshIfEnabled()
    {
        try
        {
            if (IsEnabled())
            {
                SetEnabled(true);
            }
        }
        catch (Exception)
        {
            // レジストリに書けなくても起動は続ける
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled)
        {
            key.SetValue(ValueName, BuildCommand(ExePath));
        }
        else
        {
            key.DeleteValue(ValueName, false);
        }
    }
}
