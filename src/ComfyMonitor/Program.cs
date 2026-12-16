namespace ComfyMonitor;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // 二重起動するとトレイアイコンが重複するため、ユーザー単位の Mutex で 1 つに絞る
        using var mutex = new Mutex(true, @"Local\ComfyMonitor_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        bool atStartup = Environment.GetCommandLineArgs().Skip(1)
            .Any(a => string.Equals(a, StartupRegistration.StartupArg, StringComparison.OrdinalIgnoreCase));
        // 古い版（引数なし）で登録されていると --startup が付かず前面に出てしまうので、起動のたびに形式を直す
        StartupRegistration.RefreshIfEnabled();

        Application.Run(new TrayAppContext(AppSettings.Load(), atStartup));
    }
}
