using System.Reflection;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>
/// 通知音の設定値の解釈（UI・I/O 非依存）。settings.json の Sound* には次のどれかを書く。
/// ・""（空）：Windows のサウンド設定に従ってシステム通知音を鳴らす
/// ・"none"：鳴らさない
/// ・ファイル名（例 "chimes.wav"）：%WINDIR%\Media の wav。絶対パスなら任意の wav
/// ファイルが見つからなければ Windows 既定に戻す（無音で通知を見逃さないように）。
/// </summary>
internal static class NotificationSound
{
    public const string WindowsDefault = "";
    public const string None = "none";

    /// <summary>メニューに出す候補（%WINDIR%\Media にあるものだけ出す）。</summary>
    public static readonly string[] Presets =
    [
        "Windows Notify System Generic.wav", "Windows Notify Messaging.wav", "Windows Notify Calendar.wav",
        "Windows Notify Email.wav", "chimes.wav", "chord.wav", "ding.wav", "notify.wav", "tada.wav",
        "Alarm01.wav", "Alarm02.wav", "Alarm03.wav", "Ring01.wav", "Ring02.wav", "Ring03.wav",
    ];

    public static string MediaDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");

    /// <param name="Silent">通知音を鳴らさないか。</param>
    /// <param name="File">指定された wav。null かつ Silent が false なら Windows 既定音。</param>
    internal readonly record struct Choice(bool Silent, string? File);

    public static Choice Resolve(string? setting, string mediaDir, Func<string, bool> exists)
    {
        string s = setting?.Trim() ?? "";
        if (s.Length == 0)
        {
            return new Choice(false, null);
        }

        if (s.Equals(None, StringComparison.OrdinalIgnoreCase))
        {
            return new Choice(true, null);
        }

        string path = Path.IsPathRooted(s) ? s : Path.Combine(mediaDir, s);
        return exists(path) ? new Choice(false, path) : new Choice(false, null);
    }

    /// <summary>メニューに出す名前。例：Windows 既定、なし、chimes</summary>
    public static string DisplayName(string? setting)
    {
        string s = setting?.Trim() ?? "";
        return s.Length == 0 ? "Windows 既定"
            : s.Equals(None, StringComparison.OrdinalIgnoreCase) ? "なし"
            : Path.GetFileNameWithoutExtension(s);
    }

    public static bool ShouldLoopTimer(bool enabled, bool visualAlerts, bool alarmActive, string? sound) =>
        enabled && visualAlerts && alarmActive && !string.Equals(sound?.Trim(), None, StringComparison.OrdinalIgnoreCase);

    // PlaySoundW が共有する再生枠。期限切れではタイマーの繰り返し音だけを止める。
    private static bool _timerLoopPlaying;

    public static void Play(Choice choice, bool timerLoop = false)
    {
        if (choice.File is string file)
        {
            Play(file, timerLoop);
        }
        else if (!choice.Silent)
        {
            // Windows のサウンド設定で通知音が未設定なら無音にする。
            if (PlaySoundW("SystemNotification", IntPtr.Zero, SND_ASYNC | SND_NODEFAULT | SND_ALIAS | SND_SYSTEM))
            {
                _timerLoopPlaying = timerLoop;
            }
        }
    }

    public static void Stop()
    {
        PlaySoundW(null, IntPtr.Zero, 0);
        _timerLoopPlaying = false;
    }

    public static void StopTimerLoop()
    {
        if (_timerLoopPlaying) Stop();
    }

    public static void Play(string file, bool timerLoop = false)
    {
        if (PlaySoundW(file, IntPtr.Zero, SND_ASYNC | SND_NODEFAULT | SND_FILENAME))
        {
            _timerLoopPlaying = timerLoop;
        }
        else
        {
            AppLog.Write($"sound error: {file}");
        }
    }

    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_ALIAS = 0x00010000;
    private const uint SND_FILENAME = 0x00020000;
    private const uint SND_SYSTEM = 0x00200000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundW(string? sound, IntPtr module, uint flags);
}

/// <summary>
/// 通知（バルーン）を、選んだ通知音で出す。NotifyIcon.ShowBalloonTip には「音なし」の指定が無く、
/// Windows の通知音と選んだ音が二重に鳴ってしまう。そこで NotifyIcon の内部（_window・_id）から
/// アイコンを特定し、Shell_NotifyIcon に NIIF_NOSOUND を付けて出してから、選んだ音を自分で鳴らす。
/// 内部のフィールドが取れない（.NET の版で名前が変わったなど）ときは ShowBalloonTip に戻し、選んだ音は鳴らさない。
/// </summary>
internal static class BalloonNotifier
{
    private static bool _reflectionFailedLogged;

    public static void Show(NotifyIcon icon, int timeoutMs, string title, string text, ToolTipIcon tipIcon,
        string? soundSetting, bool timerLoop = false)
    {
        var choice = NotificationSound.Resolve(soundSetting, NotificationSound.MediaDirectory, File.Exists);
        if (!TryShowSilent(icon, timeoutMs, title, text, tipIcon))
        {
            icon.ShowBalloonTip(timeoutMs, title, text, tipIcon);
            return;
        }

        NotificationSound.Play(choice, timerLoop);
    }

    private static bool TryShowSilent(NotifyIcon icon, int timeoutMs, string title, string text, ToolTipIcon tipIcon)
    {
        const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var window = typeof(NotifyIcon).GetField("_window", Flags)?.GetValue(icon) as NativeWindow;
        object? id = typeof(NotifyIcon).GetField("_id", Flags)?.GetValue(icon);
        if (window is null || window.Handle == IntPtr.Zero || id is not uint uid)
        {
            if (!_reflectionFailedLogged)
            {
                AppLog.Write("notify: NotifyIcon の内部が取れないので、Windows 既定の音で通知する");
                _reflectionFailedLogged = true;
            }

            return false;
        }

        var data = new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = window.Handle,
            uID = uid,
            uFlags = NIF_INFO,
            szInfo = text,
            szInfoTitle = title,
            uTimeoutOrVersion = (uint)timeoutMs,
            dwInfoFlags = IconFlag(tipIcon) | NIIF_NOSOUND,
        };
        return Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private static uint IconFlag(ToolTipIcon icon) => icon switch
    {
        ToolTipIcon.Info => 0x1,
        ToolTipIcon.Warning => 0x2,
        ToolTipIcon.Error => 0x3,
        _ => 0x0,
    };

    private const uint NIM_MODIFY = 0x1;
    private const uint NIF_INFO = 0x10;
    private const uint NIIF_NOSOUND = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
}
