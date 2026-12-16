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
        Application.Run(new TrayAppContext(AppSettings.Load()));
    }
}
