using System.Text.Json;

namespace ComfyMonitor;

internal enum OverlayTheme { Classic, SciFi, Cyberpunk }

/// <summary>%APPDATA%\ComfyMonitor\settings.json に保存する設定。読めなければ既定値で動く。</summary>
internal sealed class AppSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8188;
    public int PollIntervalMs { get; set; } = 1000;
    public int GpuIndex { get; set; } = 0;
    public int TempWarnC { get; set; } = 80;
    public int TempBarMinC { get; set; } = 30; // Temp バーの 0%（青）
    public int TempBarMaxC { get; set; } = 80; // Temp バーの 100%（赤）
    public double OverlayOpacity { get; set; } = 0.85;
    public string Theme { get; set; } = nameof(OverlayTheme.Classic);

    public OverlayTheme GetTheme() => Theme switch
    {
        nameof(OverlayTheme.SciFi) => OverlayTheme.SciFi,
        nameof(OverlayTheme.Cyberpunk) => OverlayTheme.Cyberpunk,
        _ => OverlayTheme.Classic,
    };
    public bool OverlayVisible { get; set; } = true;
    public int? OverlayX { get; set; }
    public int? OverlayY { get; set; }
    public double OverlayScale { get; set; } = 1.0;
    // 表示モード（"Selected"＝選択項目表示、"Compact"＝最小表示：CPU・MEM だけ）。オーバーレイのダブルクリックかメニューで切り替える
    public string DisplayMode { get; set; } = nameof(ComfyMonitor.DisplayMode.Selected);
    // タイマーフォーカスから戻る先（ダブルクリック）
    public string FocusReturnMode { get; set; } = nameof(ComfyMonitor.DisplayMode.Selected);
    public bool ShowTimer { get; set; } = false; // タイマーの行（メニューの「タイマーを表示」）
    public bool TimerLarge { get; set; } = false; // タイマーの行を倍の高さ（大きな数字）にする
    public int TimerSeconds { get; set; } = 300; // 最後に設定したタイマーの時間（秒）。リセットで戻る先
    public bool VisualAlerts { get; set; } = true; // 視覚通知（パルス・フラッシュ）を使う
    public int VisualAlertDurationSec { get; set; } = 0; // 0 は永続
    public bool LoopTimerSound { get; set; } = false; // タイマー完了のフラッシュ中は通知音を繰り返す
    public bool PulseOnQueueDone { get; set; } = false; // キュー完了の通知でオーバーレイをパルスさせる
    public bool PulseOnCoolDown { get; set; } = false;
    public bool PulseOnCoolDownRemind { get; set; } = false;
    public int HoverDelayMs { get; set; } = 500; // 最小表示中にマウスを乗せてから、オーバーレイを広げてほかの選択項目を足すまで
    public bool HoverExpand { get; set; } = true; // 最小表示中にマウスを乗せたら広げるか。false なら最小表示のまま
    public bool NotifyOnQueueDone { get; set; } = true;
    public bool NotifyOnCoolDown { get; set; } = true; // キュー完了後、GPU が CoolDownTempC 未満に冷えたら通知
    public int CoolDownTempC { get; set; } = 42;
    // 通知音（NotificationSound）。"" は Windows 既定、"none" は鳴らさない、ファイル名は %WINDIR%\Media の wav、絶対パスは任意の wav
    public string SoundQueueDone { get; set; } = "";
    public string SoundCoolDown { get; set; } = "";
    public string SoundCoolDownRemind { get; set; } = "";
    public string SoundTimerDone { get; set; } = "";
    public int CoolDownRemindMin { get; set; } = 0; // 冷却完了の通知から、キューが空のままこの分数が過ぎたらもう一度通知する。0 は再通知しない
    // オーバーレイに出す行（メニューの「表示する項目」）。全部 false にすると ComfyUI の行だけ出す
    // オーバーレイの横幅（等幅の文字数）。右端の枠のドラッグで変わり、枠のダブルクリックで 0（既定の 30 文字）に戻る
    public int OverlayWidthChars { get; set; } = 0;
    public bool ShowClock { get; set; } = true; // Windows の時刻（年月日時分秒）。書式はテーマに合わせる
    public bool ClockLarge { get; set; } = false; // 時分秒を 2 倍の大きさの文字で出す（日付は右に小さく）
    public bool ClockAnalog { get; set; } = false; // 四角いアナログ時計（高さ 6 行分、右側に年月日 2 段）
    public bool ClockInCompact { get; set; } = false; // 最小表示（CPU・MEM）にも時刻の行を出す
    public DateTime? ClockAlarmAt { get; set; } // 設定した単発アラームの日時。発報後に消す
    public bool ShowQueue { get; set; } = true;
    public bool ShowLast { get; set; } = true;
    public bool ShowEta { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowMem { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowVram { get; set; } = true;
    public bool ShowTemp { get; set; } = true;
    // ディスク（PDH のインスタンス名、例「0 C:」）と通信量の行。どちらも既定は出さない
    public string[] ShowDisks { get; set; } = [];
    public bool ShowNetwork { get; set; } = false;
    public string NetworkAdapter { get; set; } = ""; // 空なら既定の通信経路のアダプタ。「Wi-Fi」など接続の名前か、製品名で固定できる
    public bool PreviewEnabled { get; set; } = true; // 「表示する項目」の「画像プレビュー」（OverlayRows.Preview）
    public double PreviewIntervalSec { get; set; } = 3.0;
    public bool PreviewStopAtLast { get; set; } = false; // プレビューが一巡したら最後の画像で止める（「プレビュー切替間隔」の「最終画像で停止」）
    public int PreviewMaxImages { get; set; } = 32;
    public bool MemoMarkdown { get; set; } = false; // ???? Markdown ??
    public int MemoHeight { get; set; } = 160; // メモ欄（オーバーレイのトリプルクリック）の高さ（倍率 1 の値。画面には OverlayScale を掛けて出す）。縁のドラッグで変わる
    public bool ConfirmMemoClear { get; set; } = true; // メモ欄のゴミ箱のボタンで、消してよいかを確かめる

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ComfyMonitor");

    public static string FilePath => Path.Combine(Directory, "settings.json");

    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseUrl => $"http://{Host}:{Port}";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>このアプリが最後に書き込んだ内容。ファイル監視で、自分の保存による変更を無視するのに使う。</summary>
    public static string? LastWrittenJson { get; private set; }

    /// <summary>JSON を読んで範囲を補正する。壊れた JSON（メモ帳で編集中など）なら null。</summary>
    public static AppSettings? Parse(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            s?.Normalize();
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Normalize()
    {
        Host = string.IsNullOrWhiteSpace(Host) ? "127.0.0.1" : Host.Trim();
        Port = Port is > 0 and <= 65535 ? Port : 8188;
        PollIntervalMs = Math.Clamp(PollIntervalMs, 250, 60_000);
        GpuIndex = Math.Max(0, GpuIndex);
        OverlayOpacity = OverlayForm.ClampOpacity(OverlayOpacity);
        Theme = GetTheme().ToString();
        OverlayScale = OverlayForm.ClampScale(OverlayScale, GetMode() == ComfyMonitor.DisplayMode.TimerOnly);
        DisplayMode = OverlayMode.Parse(DisplayMode).ToString();
        var back = OverlayMode.Parse(FocusReturnMode);
        FocusReturnMode = (back == ComfyMonitor.DisplayMode.TimerOnly ? ComfyMonitor.DisplayMode.Selected : back).ToString();
        TimerSeconds = Math.Clamp(TimerSeconds, 0, (int)CountdownTimer.MaxSetTime.TotalSeconds);
        VisualAlertDurationSec = VisualAlert.NormalizeDuration(VisualAlertDurationSec);
        SoundTimerDone = SoundTimerDone?.Trim() ?? "";
        HoverDelayMs = Math.Clamp(HoverDelayMs, 0, 10_000);
        ShowDisks = ShowDisks?.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToArray() ?? [];
        NetworkAdapter = NetworkAdapter?.Trim() ?? "";
        if (TempBarMaxC <= TempBarMinC)
        {
            (TempBarMinC, TempBarMaxC) = (30, 80);
        }

        PreviewIntervalSec = double.IsFinite(PreviewIntervalSec) ? Math.Clamp(PreviewIntervalSec, 0.5, 3600) : 3.0;
        PreviewMaxImages = Math.Clamp(PreviewMaxImages, 1, 256);
        CoolDownRemindMin = Math.Clamp(CoolDownRemindMin, 0, 24 * 60);
        SoundQueueDone = SoundQueueDone?.Trim() ?? "";
        SoundCoolDown = SoundCoolDown?.Trim() ?? "";
        SoundCoolDownRemind = SoundCoolDownRemind?.Trim() ?? "";
        MemoHeight = Math.Clamp(MemoHeight, MemoForm.MinHeight, 4000);
        OverlayWidthChars = OverlayWidth.Normalize(OverlayWidthChars);
        if (ClockAnalog)
        {
            ClockLarge = false;
        }
    }

    /// <summary>
    /// 全項目を other の値で上書きする。インスタンスを差し替えないのは、各所が同じ AppSettings を参照しているため。
    /// 項目を足しても漏れないよう、書き込みできる公開プロパティをすべて写す。
    /// </summary>
    public void CopyFrom(AppSettings other)
    {
        foreach (var prop in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (prop.CanRead && prop.CanWrite)
            {
                prop.SetValue(this, prop.GetValue(other));
            }
        }
    }

    /// <summary>Show* をまとめたもの。プロパティにしないのは、CopyFrom と変更ログ（DescribeChanges）に二重に出さないため。</summary>
    // プロパティにしないのは、GetVisibleRows と同じく CopyFrom と変更ログに二重に出さないため
    public DisplayMode GetMode() => OverlayMode.Parse(DisplayMode);

    public ClockStyle GetClockStyle() => ClockAnalog ? ClockStyle.Analog
        : ClockLarge ? ClockStyle.Large
        : ClockStyle.Normal;

    public void SetClockStyle(ClockStyle style)
    {
        ClockAnalog = style == ClockStyle.Analog;
        ClockLarge = style == ClockStyle.Large;
    }

    public void SetMode(DisplayMode mode) => DisplayMode = mode.ToString();

    public OverlayRows GetVisibleRows()
    {
        var rows = OverlayRows.None;
        foreach (var (row, _) in OverlayRowSet.MenuItems)
        {
            if (IsRowVisible(row))
            {
                rows |= row;
            }
        }

        if (ShowDisks.Length > 0)
        {
            rows |= OverlayRows.Disk;
        }

        if (ShowNetwork)
        {
            rows |= OverlayRows.Net;
        }

        return rows;
    }

    public bool IsRowVisible(OverlayRows row) => row switch
    {
        OverlayRows.Clock => ShowClock,
        OverlayRows.Queue => ShowQueue,
        OverlayRows.Last => ShowLast,
        OverlayRows.Eta => ShowEta,
        OverlayRows.Cpu => ShowCpu,
        OverlayRows.Mem => ShowMem,
        OverlayRows.Gpu => ShowGpu,
        OverlayRows.Vram => ShowVram,
        OverlayRows.Temp => ShowTemp,
        OverlayRows.Preview => PreviewEnabled,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "1 行だけを指定する"),
    };

    public void SetRowVisible(OverlayRows row, bool visible)
    {
        switch (row)
        {
            case OverlayRows.Clock: ShowClock = visible; break;
            case OverlayRows.Queue: ShowQueue = visible; break;
            case OverlayRows.Last: ShowLast = visible; break;
            case OverlayRows.Eta: ShowEta = visible; break;
            case OverlayRows.Cpu: ShowCpu = visible; break;
            case OverlayRows.Mem: ShowMem = visible; break;
            case OverlayRows.Gpu: ShowGpu = visible; break;
            case OverlayRows.Vram: ShowVram = visible; break;
            case OverlayRows.Temp: ShowTemp = visible; break;
            case OverlayRows.Preview: PreviewEnabled = visible; break;
            default: throw new ArgumentOutOfRangeException(nameof(row), row, "1 行だけを指定する");
        }
    }

    public AppSettings Clone()
    {
        var c = new AppSettings();
        c.CopyFrom(this);
        return c;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && Parse(File.ReadAllText(FilePath)) is { } s)
            {
                s.Save(); // 版が上がって増えた項目も書き出し、ユーザーが編集できるようにする
                return s;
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
            string json = JsonSerializer.Serialize(this, JsonOptions);
            LastWrittenJson = json; // 書き込みより先に記録する（監視側が先に読むことがあるため）
            File.WriteAllText(FilePath, json);
        }
        catch (Exception)
        {
            // 保存失敗は致命的ではない
        }
    }
}
