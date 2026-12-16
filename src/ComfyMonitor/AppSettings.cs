using System.Text.Json;

namespace ComfyMonitor;

/// <summary>%APPDATA%\ComfyMonitor\settings.json に保存する設定。読めなければ既定値で動く。</summary>
internal sealed class AppSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8188;
    public int PollIntervalMs { get; set; } = 1000;
    public int GpuIndex { get; set; } = 0;
    public int TempWarnC { get; set; } = 80;
    public double OverlayOpacity { get; set; } = 0.85;
    public bool OverlayVisible { get; set; } = true;
    public int? OverlayX { get; set; }
    public int? OverlayY { get; set; }
    public double OverlayScale { get; set; } = 1.0;
    public bool NotifyOnQueueDone { get; set; } = true;

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ComfyMonitor");

    public static string FilePath => Path.Combine(Directory, "settings.json");

    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseUrl => $"http://{Host}:{Port}";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null)
                {
                    s.PollIntervalMs = Math.Clamp(s.PollIntervalMs, 250, 60_000);
                    s.OverlayOpacity = Math.Clamp(s.OverlayOpacity, 0.2, 1.0);
                    s.OverlayScale = OverlayForm.ClampScale(s.OverlayScale);
                    return s;
                }
            }
        }
        catch (Exception)
        {
            // 壊れた設定ファイルでも起動を止めない
        }

        var created = new AppSettings();
        created.Save();
        return created;
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception)
        {
            // 保存失敗は致命的ではない
        }
    }
}
