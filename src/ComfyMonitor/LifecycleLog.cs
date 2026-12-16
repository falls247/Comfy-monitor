using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ComfyMonitor;

/// <summary>
/// 起動・終了・未処理の例外を monitor.log に書く。「何もしていないのに消えた」ときに原因を切り分けるため。
/// 外から強制終了（TerminateProcess、taskkill /F、親のジョブごと終了など）されたときは何も書けないので、
/// 「start はあるのに exit も process exit も無い」ことが、強制終了された印になる。
/// </summary>
internal static class LifecycleLog
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info,
        int size, out int returnLength);

    /// <summary>Main の先頭で呼ぶ。Mutex を取る前なので、二重起動ですぐ終わる起動も記録される。</summary>
    public static void Launch()
    {
        string version = typeof(LifecycleLog).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?";
        string args = string.Join(' ', Environment.GetCommandLineArgs().Skip(1));
        AppLog.Write($"launch: v{version} parent={DescribeParent()} args=[{args}] exe={Environment.ProcessPath}");
    }

    /// <summary>Mutex を取れた後、UI を作る前に呼ぶ。未処理の例外と、Windows からの終了要求を記録する。</summary>
    public static void Install()
    {
        // UI スレッドの例外はログに書いて動き続ける（既定のダイアログは常駐アプリでは見落とされ、押すと終了してしまう）
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppLog.Write($"ui exception: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Write($"fatal exception (terminating={e.IsTerminating}): {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write($"unobserved task exception: {e.Exception}");
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AppLog.Write($"process exit (code {Environment.ExitCode})");
        SystemEvents.SessionEnding += (_, e) => AppLog.Write($"session ending: {e.Reason}");
        SystemEvents.SessionEnded += (_, e) => AppLog.Write($"session ended: {e.Reason}");
    }

    /// <summary>親プロセスの PID と名前。取れなければ「?」。親が先に終わっていることもある。</summary>
    private static string DescribeParent()
    {
        try
        {
            var info = new ProcessBasicInformation();
            using var self = Process.GetCurrentProcess();
            if (NtQueryInformationProcess(self.Handle, 0, ref info, Marshal.SizeOf(info), out _) != 0)
            {
                return "?";
            }

            int ppid = info.InheritedFromUniqueProcessId.ToInt32();
            try
            {
                using var parent = Process.GetProcessById(ppid);
                return $"{ppid}({parent.ProcessName})";
            }
            catch (ArgumentException)
            {
                return $"{ppid}(終了済み)";
            }
        }
        catch (Exception)
        {
            return "?";
        }
    }

    /// <summary>ExitThread を誰が呼んだかを残す（理由が分からない終了のときだけ使う）。</summary>
    public static string CallerSummary(int skipFrames)
    {
        var frames = new StackTrace(skipFrames + 1, false).GetFrames()
            .Select(f => f.GetMethod())
            .Where(m => m is not null)
            .Take(6)
            .Select(m => $"{m!.DeclaringType?.Name}.{m.Name}");
        return string.Join(" <- ", frames);
    }
}
