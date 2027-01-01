using System.Drawing;

namespace ComfyMonitor.Tests;

public class HistoryParserTests
{
    private const string Success = """
        {"abc-123": {"prompt": [], "outputs": {}, "status": {"status_str": "success", "completed": true,
          "messages": [
            ["execution_start", {"prompt_id": "abc-123", "timestamp": 1000000}],
            ["execution_cached", {"nodes": [], "prompt_id": "abc-123", "timestamp": 1000005}],
            ["execution_success", {"prompt_id": "abc-123", "timestamp": 1042300}]
          ]}}}
        """;

    [Fact]
    public void Parse_Success_ComputesDuration()
    {
        var r = HistoryParser.Parse(Success);

        Assert.NotNull(r);
        Assert.Equal("abc-123", r!.PromptId);
        Assert.Equal("success", r.Status);
        Assert.Equal(TimeSpan.FromMilliseconds(42300), r.Duration);
        Assert.Equal("42.3s (success)", Format.LastRun(r));
    }

    [Fact]
    public void Parse_Error_ReportsErrorStatus()
    {
        const string json = """
            {"p1": {"status": {"status_str": "error", "messages": [
              ["execution_start", {"timestamp": 10}],
              ["execution_error", {"timestamp": 70010, "exception_message": "OOM"}]
            ]}}}
            """;

        var r = HistoryParser.Parse(json);

        Assert.Equal("error", r!.Status);
        Assert.Equal(TimeSpan.FromSeconds(70), r.Duration);
        Assert.Equal("1:10 (error)", Format.LastRun(r));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"p1": {"outputs": {}}}""")]
    public void Parse_EmptyOrMalformed_ReturnsNull(string json)
    {
        Assert.Null(HistoryParser.Parse(json));
    }
}

public class QueueTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0);

    [Fact]
    public void Drain_FiresOnceWithCountAndElapsed()
    {
        var t = new QueueTracker();

        Assert.Null(t.Update(0, T0));
        Assert.Null(t.Update(3, T0.AddSeconds(1)));
        Assert.Null(t.Update(2, T0.AddSeconds(30)));
        var done = t.Update(0, T0.AddSeconds(91));
        Assert.Null(t.Update(0, T0.AddSeconds(92)));

        Assert.NotNull(done);
        Assert.Equal(3, done!.PromptCount);
        Assert.Equal(TimeSpan.FromSeconds(90), done.Elapsed);
    }

    [Fact]
    public void TransientTimeout_StillFiresOnDrain()
    {
        // 生成の終盤で 1 回だけタイムアウトしても、完了通知を取りこぼさない
        var t = new QueueTracker();

        Assert.Null(t.Update(2, T0));
        Assert.Null(t.Update(1, T0.AddSeconds(30)));
        Assert.Null(t.Update(null, T0.AddSeconds(60)));
        var done = t.Update(0, T0.AddSeconds(62));

        Assert.NotNull(done);
        Assert.Equal(2, done!.PromptCount);
    }

    [Fact]
    public void ReconnectAtZero_DoesNotFire()
    {
        var t = new QueueTracker();

        Assert.Null(t.Update(2, T0));
        Assert.Null(t.Update(null, T0.AddSeconds(5))); // ComfyUI 停止
        Assert.Null(t.Update(0, T0.AddSeconds(30)));   // 再起動後は空
    }
}

public class OverlayColorTests
{
    [Theory]
    [InlineData(379, 219, 1.4)]
    [InlineData(276, 120, 1.0)]
    public void SciFiAccents_MatchOnBothSides(int width, int height, double scale)
    {
        int pad = OverlayForm.ThemePadding(scale);
        using var frame = new Bitmap(width, height);
        using var g = Graphics.FromImage(frame);
        OverlayForm.DrawFrame(g, frame.Size, 255, false, pad);
        int pixels = 0;
        for (int y = pad; y < height - pad; y++)
        for (int x = 2; x < pad; x++)
        {
            bool left = frame.GetPixel(x, y).ToArgb() == Color.Turquoise.ToArgb();
            bool right = frame.GetPixel(width - 1 - x, y).ToArgb() == Color.Turquoise.ToArgb();
            Assert.Equal(left, right);
            if (left) pixels++;
        }
        Assert.True(pixels > 0);
    }

    [Theory]
    [InlineData(175, 138, 10)]
    [InlineData(377, 298, 17)]
    [InlineData(416, 86, 22)]
    public void CyberFrame_LeavesCutCornersTransparent(int width, int height, int pad)
    {
        using var frame = new Bitmap(width, height);
        using var g = Graphics.FromImage(frame);
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        OverlayForm.DrawFrame(g, frame.Size, 140, true, pad);
        for (int x = 0; x < pad; x++)
        for (int y = 0; x + y < pad - 1; y++)
        {
            Assert.Equal(0, frame.GetPixel(x, y).A);
            Assert.Equal(0, frame.GetPixel(width-1-x, y).A);
            Assert.Equal(0, frame.GetPixel(x, height-1-y).A);
            Assert.Equal(0, frame.GetPixel(width-1-x, height-1-y).A);
        }
        Assert.Equal(140, frame.GetPixel(width/2, height/2).A);
    }

    [Theory]
    [InlineData(79u, "Gainsboro")]
    [InlineData(80u, "Orange")]
    [InlineData(85u, "OrangeRed")]
    public void TempColor_UsesThreshold(uint temp, string expected)
    {
        Assert.Equal(expected, OverlayForm.TempColor(temp, 80).Name);
    }
}

public class OverlayScaleTests
{
    [Fact]
    public void FocusScale_UsesHigherLimitAndPersists()
    {
        Assert.Equal(9.0, OverlayForm.NextScale(8.9, 240, true));
        Assert.Equal(3.0, OverlayForm.NextScale(8.9, 240));
        var settings = AppSettings.Parse("""{"DisplayMode":"TimerOnly","OverlayScale":8}""")!;
        Assert.Equal(8, settings.OverlayScale);
    }

    [Fact]
    public void TimerButtons_FitNarrowRows()
    {
        int height = TimerLayout.FitButtonHeight(180, 30, 2);
        var rects = TimerLayout.ButtonRects(new System.Drawing.Rectangle(0, 0, 180, 40), height, 2);
        Assert.True(rects[0].Left >= 90);
        Assert.Equal(180, rects[^1].Right);
    }

    [Theory]
    [InlineData(1.0, 120, 1.1)]
    [InlineData(1.0, -120, 0.91)]
    [InlineData(2.9, 240, 3.0)]   // 上限で止まる
    [InlineData(0.52, -120, 0.5)] // 下限（標準の半分）で止まる
    public void NextScale_StepsAndClamps(double current, int delta, double expected)
    {
        Assert.Equal(expected, OverlayForm.NextScale(current, delta), 2);
    }
}

public class PreviewTests
{
    [Fact]
    public void Parse_PrefersOutputImagesOverTemp()
    {
        // 実データと同じ形: PreviewImage(temp) と SaveImage(output) が混在
        const string json = """
            {"p1": {"status": {"status_str": "success", "messages": []}, "outputs": {
              "199": {"images": [{"filename": "ComfyUI_temp_a_00424_.png", "subfolder": "", "type": "temp"}]},
              "103": {"images": [
                {"filename": "ComfyUI_170194_.png", "subfolder": "", "type": "output"},
                {"filename": "ComfyUI_170195_.png", "subfolder": "sub", "type": "output"}]},
              "50": {"text": ["not an image"]}
            }}}
            """;

        var r = HistoryParser.Parse(json)!;

        Assert.Equal(["ComfyUI_170194_.png", "ComfyUI_170195_.png"], r.Images.Select(i => i.Filename));
        Assert.Equal("sub", r.Images[1].Subfolder);
    }

    [Fact]
    public void Parse_FallsBackToTempWhenNoOutput()
    {
        const string json = """
            {"p1": {"status": {"status_str": "success", "messages": []}, "outputs": {
              "9": {"images": [{"filename": "t.png", "subfolder": "", "type": "temp"}]}}}}
            """;

        Assert.Equal("temp", Assert.Single(HistoryParser.Parse(json)!.Images).Type);
    }

    [Theory]
    [InlineData(1024, 1536, 256, 256, false, 171, 256)] // 縦長を枠に収める
    [InlineData(100, 50, 256, 256, false, 100, 50)]     // 小さい画像は拡大しない
    [InlineData(100, 50, 256, 256, true, 256, 128)]     // 表示時は枠いっぱいに拡大
    public void Fit_KeepsAspectRatio(int sw, int sh, int bw, int bh, bool up, int ew, int eh)
    {
        Assert.Equal(new Size(ew, eh), Thumbnail.Fit(new Size(sw, sh), new Size(bw, bh), up));
    }

}

public class BarAnimatorTests
{
    [Fact]
    public void Step_ApproachesTargetSmoothlyThenStops()
    {
        var a = new BarAnimator { TimeConstantMs = 100 };
        a.SetTarget("gpu", 0.0); // 初回は即時
        Assert.False(a.IsAnimating);

        a.SetTarget("gpu", 1.0);
        Assert.True(a.Step(100));
        Assert.Equal(1 - Math.Exp(-1), a.Get("gpu"), 6); // τ 経過で約 63%

        for (int i = 0; i < 100 && a.Step(16); i++) { }
        Assert.False(a.IsAnimating);
        Assert.Equal(1.0, a.Get("gpu"));
    }

    [Theory]
    [InlineData(1000, 300)]
    [InlineData(100, 80)]      // 下限
    [InlineData(10000, 1500)]  // 上限
    public void TimeConstantFor_ScalesWithPollInterval(int pollMs, double expected)
    {
        Assert.Equal(expected, BarAnimator.TimeConstantFor(pollMs));
    }
}

public class EtaEstimatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 21, 0, 0, TimeSpan.FromHours(9));

    private static LastRunInfo Run(string status, double sec, DateTimeOffset endedAt) =>
        new("p", TimeSpan.FromSeconds(sec), status, [], endedAt);

    [Fact]
    public void Continuous_UsesPreviousEndAsCurrentStart()
    {
        var e = new EtaEstimator();
        // 直前の 1 件が 40 秒で 21:00:00 に終わり、10 秒経過。残り 3 件（実行中 1 + 待ち 2）
        var eta = e.Update(3, Run("success", 40, T0), T0.AddSeconds(10))!;

        Assert.Equal(TimeSpan.FromSeconds(40 * 2 + 30), eta.Remaining);
        Assert.Equal(T0.AddSeconds(120), eta.FinishAt);
        Assert.Equal(0.25, eta.CurrentProgress, 6);
        Assert.Equal("1:50 (21:02:00)", Format.Eta(eta));
    }

    [Fact]
    public void QueuedAfterIdle_StartsFromEnqueueTime()
    {
        var e = new EtaEstimator();
        var last = Run("success", 60, T0.AddHours(-1)); // 1 時間前に終わった実行
        Assert.Null(e.Update(0, last, T0));
        var eta = e.Update(1, last, T0.AddSeconds(1))!;
        eta = e.Update(1, last, T0.AddSeconds(21))!;

        Assert.Equal(TimeSpan.FromSeconds(40), eta.Remaining); // 0→1 になってから 20 秒経過
    }

    [Fact]
    public void ErrorRun_DoesNotReplacePerPromptTime()
    {
        var e = new EtaEstimator();
        e.Update(2, Run("success", 30, T0), T0);
        var eta = e.Update(1, Run("error", 0.2, T0.AddSeconds(30)), T0.AddSeconds(30))!;

        Assert.Equal(TimeSpan.FromSeconds(30), eta.Remaining);
    }

    [Fact]
    public void NoHistoryOrEmptyQueue_ReturnsNull()
    {
        var e = new EtaEstimator();
        Assert.Null(e.Update(3, null, T0));
        Assert.Null(e.Update(0, Run("success", 30, T0), T0));
        Assert.Null(e.Update(null, Run("success", 30, T0), T0));
    }
}

public class TempBarTests
{
    [Theory]
    [InlineData(25u, 0.0)]  // 30°C 未満は 0
    [InlineData(30u, 0.0)]
    [InlineData(55u, 0.5)]
    [InlineData(80u, 1.0)]
    [InlineData(92u, 1.0)]  // 80°C 超は 1
    public void TempFraction_Maps30To80(uint temp, double expected)
    {
        Assert.Equal(expected, OverlayForm.TempFraction(temp, 30, 80), 6);
    }

    [Fact]
    public void HeatColor_GoesFromBlueToRed()
    {
        var cold = OverlayForm.HeatColor(0);
        var mid = OverlayForm.HeatColor(0.5);
        var hot = OverlayForm.HeatColor(1);

        Assert.True(cold.B > cold.R && cold.B > cold.G);
        Assert.True(mid.G > mid.R && mid.G > mid.B);
        Assert.True(hot.R > hot.G && hot.R > hot.B);
    }
}

public class PreviewPlaylistTests
{
    private sealed class Item(string name) : IDisposable
    {
        public string Name { get; } = name;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Remove_DeletedItem_DisposesAndKeepsCurrent()
    {
        Item a = new("a"), b = new("b"), c = new("c");
        using var p = new PreviewPlaylist<Item>();
        p.Replace([a, b, c]);
        p.MoveTo(c);

        Assert.True(p.Remove(a)); // ユーザーが a を削除した

        Assert.True(a.Disposed);
        Assert.Same(c, p.Current);
        Assert.Same(b, p.Next);
        Assert.Equal(2, p.Count);
    }

    [Fact]
    public void Remove_CurrentLastItem_WrapsAndEmptyIsSafe()
    {
        Item a = new("a"), b = new("b");
        using var p = new PreviewPlaylist<Item>();
        p.Replace([a, b]);
        p.MoveTo(b);

        p.Remove(b);
        Assert.Same(a, p.Current);
        Assert.Same(a, p.Next); // 1 枚なら次も自分（存在確認だけ行う）

        p.Remove(a);
        Assert.Null(p.Current);
        Assert.False(p.MoveTo(a));
    }

    [Fact]
    public void StopAtLast_StaysOnLastAndResumesWhenOff()
    {
        Item a = new("a"), b = new("b");
        using var p = new PreviewPlaylist<Item> { StopAtLast = true };
        p.Replace([a, b]);

        Assert.Same(b, p.Next);
        p.MoveTo(b);
        Assert.Same(b, p.Next); // 一巡したら最後で止まる（存在確認だけ続ける）

        p.StopAtLast = false;
        Assert.Same(a, p.Next); // 外すと先頭へ戻って回る
    }

    [Fact]
    public void StopAtLast_RemovingLast_FallsBackToNewLast()
    {
        Item a = new("a"), b = new("b"), c = new("c");
        using var p = new PreviewPlaylist<Item> { StopAtLast = true };
        p.Replace([a, b, c]);
        p.MoveTo(c);

        p.Remove(c); // 止まっていた最後の画像が削除された

        Assert.Same(b, p.Current); // 先頭に戻って再び回らない
        Assert.Same(b, p.Next);
    }

    [Fact]
    public void Replace_DisposesOldAndBumpsGeneration()
    {
        Item a = new("a");
        using var p = new PreviewPlaylist<Item>();
        p.Replace([a]);
        int gen = p.Generation;

        p.Replace([new Item("x")]);

        Assert.True(a.Disposed);
        Assert.NotEqual(gen, p.Generation);
    }
}

public class StartupRegistrationTests
{
    [Theory]
    [InlineData("\"C:\\Apps\\Comfy Monitor\\ComfyMonitor.exe\" --startup", "C:\\Apps\\Comfy Monitor\\ComfyMonitor.exe")]
    [InlineData("\"C:\\a\\ComfyMonitor.exe\"", "C:\\a\\ComfyMonitor.exe")] // 古い形式
    [InlineData("C:\\a\\ComfyMonitor.exe --startup", "C:\\a\\ComfyMonitor.exe")]
    [InlineData("", null)]
    public void ParseExePath_HandlesQuotedAndArgs(string command, string? expected)
    {
        Assert.Equal(expected, StartupRegistration.ParseExePath(command));
    }

    [Fact]
    public void BuildCommand_AddsStartupArg()
    {
        Assert.Equal("\"C:\\a b\\x.exe\" --startup", StartupRegistration.BuildCommand("C:\\a b\\x.exe"));
    }
}

public class CoolDownReminderTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 22, 0, 0);
    private static readonly CoolDownReady Ready = new(40, 68, TimeSpan.FromMinutes(2));
    private static readonly TimeSpan ThreeMin = TimeSpan.FromMinutes(3);

    [Fact]
    public void FiresOnceAfterDelayWhileQueueEmpty()
    {
        var r = new CoolDownReminder();

        Assert.Null(r.Update(Ready, null, 0, ThreeMin, T0));                       // 冷却完了。ここから数える
        Assert.Null(r.Update(null, null, 0, ThreeMin, T0.AddSeconds(179)));
        Assert.Equal(TimeSpan.FromMinutes(3), r.Update(null, null, 0, ThreeMin, T0.AddMinutes(3)));
        Assert.Null(r.Update(null, null, 0, ThreeMin, T0.AddMinutes(10)));         // 2 回目は出ない
    }

    [Theory]
    [InlineData(1)]    // 次のキューを入れた
    [InlineData(null)] // ComfyUI を閉じた
    public void CancelledWhenQueueStartsOrDisconnects(int? queue)
    {
        var r = new CoolDownReminder();
        r.Update(Ready, null, 0, ThreeMin, T0);

        Assert.Null(r.Update(null, null, queue, ThreeMin, T0.AddMinutes(1)));
        Assert.Null(r.Update(null, null, 0, ThreeMin, T0.AddMinutes(5)));          // 空に戻っても出ない
        Assert.False(r.IsPending);
    }

    [Fact]
    public void Remaining_CountsDownAndClearsAfterFire()
    {
        var r = new CoolDownReminder();
        Assert.Null(r.Remaining(ThreeMin, T0));                                    // 待っていない

        r.Update(Ready, null, 0, ThreeMin, T0);
        Assert.Equal(TimeSpan.FromSeconds(55), r.Remaining(ThreeMin, T0.AddSeconds(125)));

        r.Update(null, null, 0, ThreeMin, T0.AddMinutes(3));                       // 再通知した
        Assert.Null(r.Remaining(ThreeMin, T0.AddMinutes(3)));
    }

    [Theory]
    [InlineData(42, false, null, "  Alert <42°C")]
    [InlineData(42, true, null, "  Cooling <42°C")]
    [InlineData(42, false, 125.2, "  Alert in 2min06sec")] // 秒は切り上げ
    [InlineData(null, false, 125.0, "")]                    // 冷却の通知が OFF
    public void CoolingLabel_ShowsCountdownWhileReminding(int? thresholdC, bool waiting, double? remindSec, string expected)
    {
        TimeSpan? remindIn = remindSec is double s ? TimeSpan.FromSeconds(s) : null;
        Assert.Equal(expected, OverlayForm.CoolingLabel(thresholdC, waiting, remindIn));
    }

    [Fact]
    public void ZeroDelayMeansOff()
    {
        var r = new CoolDownReminder();

        Assert.Null(r.Update(Ready, null, 0, TimeSpan.Zero, T0));
        Assert.False(r.IsPending);
    }
}

public class NotificationSoundTests
{
    [Theory]
    [InlineData(true, true, true, "ding.wav", true)]
    [InlineData(true, true, true, "", true)]
    [InlineData(true, true, true, "none", false)]
    [InlineData(false, true, true, "ding.wav", false)]
    [InlineData(true, false, true, "ding.wav", false)]
    [InlineData(true, true, false, "ding.wav", false)]
    public void TimerSoundLoop_RequiresEnabledVisualAlarmAndSound(bool loop, bool visual, bool active, string sound, bool expected)
    {
        Assert.Equal(expected, NotificationSound.ShouldLoopTimer(loop, visual, active, sound));
    }

    private const string Media = @"C:\Windows\Media";

    [Theory]
    [InlineData("", false, null)]                                   // Windows 既定
    [InlineData(" NONE ", true, null)]                              // 鳴らさない
    [InlineData("chimes.wav", false, @"C:\Windows\Media\chimes.wav")] // Media のファイル名
    [InlineData(@"D:\snd\bell.wav", false, @"D:\snd\bell.wav")]      // 絶対パス
    [InlineData("missing.wav", false, null)]                        // 見つからなければ Windows 既定に戻す
    public void Resolve_MapsSettingToChoice(string setting, bool silent, string? file)
    {
        var c = NotificationSound.Resolve(setting, Media, p => !p.Contains("missing"));

        Assert.Equal(silent, c.Silent);
        Assert.Equal(file, c.File);
    }

    [Theory]
    [InlineData("", "Windows 既定")]
    [InlineData("none", "なし")]
    [InlineData(@"D:\snd\bell.wav", "bell")]
    public void DisplayName_IsShortForMenu(string setting, string expected)
    {
        Assert.Equal(expected, NotificationSound.DisplayName(setting));
    }
}

public class CoolDownTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 22, 0, 0);
    private static readonly QueueCompletion Done = new(3, TimeSpan.FromMinutes(5));

    [Fact]
    public void AfterDrain_FiresOnceWhenBelowThreshold()
    {
        var c = new CoolDownTracker();

        Assert.Null(c.Update(null, 1, 70, 42, T0));        // 生成中は待たない
        Assert.False(c.IsWaiting);
        Assert.Null(c.Update(Done, 0, 68, 42, T0));        // 完了。まだ熱い
        Assert.True(c.IsWaiting);
        Assert.Null(c.Update(null, 0, 42, 42, T0.AddSeconds(60)));   // ちょうど 42°C は「下回った」ではない
        var ready = c.Update(null, 0, 41, 42, T0.AddSeconds(95));
        Assert.Null(c.Update(null, 0, 40, 42, T0.AddSeconds(96)));   // 2 回目は出ない

        Assert.NotNull(ready);
        Assert.Equal(41u, ready!.TempC);
        Assert.Equal(68u, ready.TempAtDrain);
        Assert.Equal(TimeSpan.FromSeconds(95), ready.WaitedSinceDrain);
    }

    [Fact]
    public void RequeuedBeforeCooling_Cancels()
    {
        var c = new CoolDownTracker();

        c.Update(Done, 0, 65, 42, T0);
        Assert.Null(c.Update(null, 2, 60, 42, T0.AddSeconds(10)));  // 冷える前に次を投入した
        Assert.False(c.IsWaiting);
        Assert.Null(c.Update(null, 2, 40, 42, T0.AddSeconds(20)));
    }

    [Fact]
    public void AlreadyCoolAtDrain_FiresImmediately_AndSurvivesDisconnect()
    {
        var c = new CoolDownTracker();
        Assert.NotNull(c.Update(Done, 0, 39, 42, T0));          // 完了時点で冷えている → 完了通知とまとめる

        c.Update(Done, 0, 60, 42, T0);
        Assert.Null(c.Update(null, null, null, 42, T0.AddSeconds(5)));  // 未接続・GPU 値なしでも待ち続ける
        Assert.True(c.IsWaiting);
        Assert.NotNull(c.Update(null, null, 41, 42, T0.AddSeconds(30)));
    }
}

public class OverlayOpacityTests
{
    [Theory]
    [InlineData(0.85, 120, 0.9)]
    [InlineData(0.85, -120, 0.8)]
    [InlineData(0.98, 240, 1.0)]   // 上限
    [InlineData(0.22, -120, 0.2)]  // 下限（真っ透明にして見失わないように）
    public void NextOpacity_StepsAndClamps(double current, int delta, double expected)
    {
        Assert.Equal(expected, OverlayForm.NextOpacity(current, delta), 2);
    }
}

public class SettingsReloadTests
{
    [Theory]
    [InlineData("{}", "Classic")]
    [InlineData("""{"Theme":"unknown"}""", "Classic")]
    [InlineData("""{"Theme":"SciFi"}""", "SciFi")]
    [InlineData("""{"Theme":"Cyberpunk"}""", "Cyberpunk")]
    public void Reload_NormalizesAndCopiesTheme(string json, string expected)
    {
        var current = new AppSettings { Theme = "Cyberpunk" };
        current.CopyFrom(AppSettings.Parse(json)!);
        Assert.Equal(expected, current.Theme);
        Assert.Equal(expected, current.GetTheme().ToString());
    }

    [Fact]
    public void Parse_NormalizesValues_AndKeepsDefaultsForMissingKeys()
    {
        var s = AppSettings.Parse("""{ "CoolDownTempC": 45, "PollIntervalMs": 10, "OverlayOpacity": 5, "TempBarMinC": 90, "TempBarMaxC": 50 }""")!;

        Assert.Equal(45, s.CoolDownTempC);
        Assert.Equal(250, s.PollIntervalMs);           // 下限に補正
        Assert.Equal(1.0, s.OverlayOpacity);           // 上限に補正
        Assert.Equal((30, 80), (s.TempBarMinC, s.TempBarMaxC)); // 逆転していたら既定に戻す
        Assert.True(s.NotifyOnCoolDown);               // 書かれていない項目は既定値
    }

    [Theory]
    [InlineData("""{ "CoolDownTempC": 45, """)]  // メモ帳で編集途中・保存途中
    [InlineData("""{ "CoolDownTempC": "abc" }""")]
    public void Parse_BrokenJson_ReturnsNull(string json)
    {
        Assert.Null(AppSettings.Parse(json));
    }

    [Fact]
    public void CopyFrom_CopiesEveryWritableProperty()
    {
        var target = new AppSettings();
        var source = AppSettings.Parse("""
            { "Host": "192.168.0.5", "Port": 8189, "CoolDownTempC": 40, "NotifyOnCoolDown": false,
              "PreviewIntervalSec": 7, "OverlayX": 10, "OverlayY": 20, "GpuIndex": 1 }
            """)!;

        target.CopyFrom(source);

        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
        {
            Assert.Equal(p.GetValue(source), p.GetValue(target));
        }

        Assert.Equal("http://192.168.0.5:8189", target.BaseUrl);
    }
}

public class SinceFinishedTests
{
    [Fact]
    public void SinceFinished_ShowsElapsedAndFinishTime()
    {
        var ended = new DateTimeOffset(2026, 12, 16, 21, 45, 12, TimeSpan.FromHours(9));

        Assert.Equal($"Done +2:35 ({ended.ToLocalTime():HH:mm:ss})", Format.SinceFinished(ended, ended.AddSeconds(155.9)));
        Assert.StartsWith("Done +1:02:03 ", Format.SinceFinished(ended, ended.AddSeconds(3723)));
        Assert.StartsWith("Done +0:00 ", Format.SinceFinished(ended, ended.AddSeconds(-5))); // 時計のずれでもマイナスにしない
    }
}

public class CoolDownResumeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 22, 30, 0, TimeSpan.FromHours(9));
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    [Fact]
    public void Resume_WhenRecentlyFinishedAndStillHot_ThenFiresWhenCooled()
    {
        var c = new CoolDownTracker();

        Assert.True(c.ResumeAfterRestart(0, Now.AddMinutes(-5), 55, 40, Now, Window));
        Assert.True(c.IsWaiting);
        var ready = c.Update(null, 0, 39, 40, Now.LocalDateTime.AddMinutes(2));

        Assert.NotNull(ready);
        Assert.Equal(TimeSpan.FromMinutes(7), ready!.WaitedSinceDrain); // 実際の終了時刻から数える
    }

    [Theory]
    [InlineData(2, -5, 55u)]    // まだキューがある（通常の流れで扱う）
    [InlineData(0, -45, 55u)]   // 生成が終わってから時間が経ちすぎている
    [InlineData(0, -5, 38u)]    // もう冷えている
    public void Resume_Skipped(int queue, int endedMinutesAgo, uint temp)
    {
        var c = new CoolDownTracker();
        Assert.False(c.ResumeAfterRestart(queue, Now.AddMinutes(endedMinutesAgo), temp, 40, Now, Window));
        Assert.False(c.IsWaiting);
    }

    [Fact]
    public void DescribeChanges_ListsChangedKeys()
    {
        var before = new AppSettings();
        var after = before.Clone();
        after.CoolDownTempC = 40;

        Assert.Equal("CoolDownTempC 42 -> 40", TrayAppContext.DescribeChanges(before, after));
        Assert.Equal("変更なし", TrayAppContext.DescribeChanges(before, before.Clone()));
    }
}

public class SystemMonitorTests
{
    [Fact]
    public void CpuPercent_FromIdleShareOfKernelPlusUser()
    {
        // kernel には idle が含まれる。kernel 差 600 万（うち idle 450 万）+ user 差 400 万 → 1 - 450/1000 = 55%
        var prev = new CpuTimes(Idle: 10_000_000, Kernel: 20_000_000, User: 5_000_000);
        var cur = new CpuTimes(Idle: 14_500_000, Kernel: 26_000_000, User: 9_000_000);
        Assert.Equal(55.0, SystemMonitor.CpuPercent(prev, cur)!.Value, 6);
    }

    [Fact]
    public void CpuPercent_NullWhenSampleTooShortOrBackwards()
    {
        var prev = new CpuTimes(1_000_000, 2_000_000, 1_000_000);
        // 続けて呼んだ（差が 100ms 分に満たない）ときは 0% や 100% に振れるので使わない
        Assert.Null(SystemMonitor.CpuPercent(prev, prev with { Kernel = prev.Kernel + 156_250 }));
        Assert.Null(SystemMonitor.CpuPercent(prev, prev with { User = 0 }));
    }

    [Fact]
    public void NewDisplaySettings_DefaultOnWhenMissing()
    {
        // 前の版の settings.json にはキーが無い。更新しても、すべての行が出る
        var s = AppSettings.Parse("""{"Port": 8188}""")!;
        var all = OverlayRowSet.MenuItems.Aggregate(OverlayRows.None, (acc, m) => acc | m.Row);
        Assert.Equal(all, s.GetVisibleRows());
    }

    [Fact]
    public void RowVisibility_MapsEachSettingToItsOwnRow()
    {
        // Show* と行の対応を取り違えると、別の行が消える
        var s = AppSettings.Parse("""{"ShowLast": false, "ShowVram": false}""")!;
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Last));
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Vram));
        Assert.True(s.GetVisibleRows().HasFlag(OverlayRows.Gpu));

        s.SetRowVisible(OverlayRows.Last, true);
        Assert.True(s.ShowLast);
    }

    [Fact]
    public void RowVisibility_NeverEmpty()
    {
        // 全部オフでも ComfyUI の行は出す（空の窓はつかめなくなる）。メニューでは最後の 1 行をオフにさせない
        Assert.Equal(OverlayRows.Queue, OverlayRowSet.Effective(OverlayRows.None));
        Assert.Equal(OverlayRows.Cpu, OverlayRowSet.Effective(OverlayRows.Cpu));
        Assert.False(OverlayRowSet.CanHide(OverlayRows.Temp, OverlayRows.Temp));
        Assert.True(OverlayRowSet.CanHide(OverlayRows.Temp | OverlayRows.Gpu, OverlayRows.Temp));
        Assert.True(OverlayRowSet.CanHide(OverlayRows.Temp, OverlayRows.Gpu)); // オフの行（オンに戻す操作）はいつでも選べる
    }

    [Fact]
    public void Preview_IsARowButNotCountedAsText()
    {
        // プレビューも「表示する項目」の 1 つ。settings.json のキーは互換のため PreviewEnabled のまま
        var s = AppSettings.Parse("""{"PreviewEnabled": false}""")!;
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Preview));
        s.SetRowVisible(OverlayRows.Preview, true);
        Assert.True(s.PreviewEnabled);

        // 文字の行が 1 行とプレビューのとき：プレビューは消せるが、文字の最後の 1 行は消せない
        var v = OverlayRows.Cpu | OverlayRows.Preview;
        Assert.True(OverlayRowSet.CanHide(v, OverlayRows.Preview));
        Assert.False(OverlayRowSet.CanHide(v, OverlayRows.Cpu));
        // 文字の行が無ければ ComfyUI の行を足す（プレビューはそのまま）
        Assert.Equal(OverlayRows.Queue | OverlayRows.Preview, OverlayRowSet.Effective(OverlayRows.Preview));
    }

    [Fact]
    public void Clock_MapsToShowClockAndFormatsPerTheme()
    {
        var s = AppSettings.Parse("""{"ShowClock": false}""")!;
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Clock));
        Assert.False(s.ClockLarge); // 大きく出すのは既定でオフ
        s.SetRowVisible(OverlayRows.Clock, true);
        Assert.True(s.ShowClock);

        // 書式はテーマごと。どれも年月日時分秒を含み、行の幅（30 文字）に収まる。ロケールに左右されない
        var t = new DateTime(2026, 1, 2, 3, 4, 5);
        Assert.Equal("Time : 2026/01/02 03:04:05", OverlayForm.ClockText(OverlayTheme.Classic, t));
        Assert.Equal("TIME : 2026-01-02T03:04:05", OverlayForm.ClockText(OverlayTheme.SciFi, t));
        Assert.Equal("TIME : 2026.01.02 // 03:04:05", OverlayForm.ClockText(OverlayTheme.Cyberpunk, t));
        // サイバーパンクだけ、日付を右側の青いネオン（角飾りの Cyan）に合わせる
        Assert.Equal(System.Drawing.Color.Cyan, OverlayForm.ClockDateColor(OverlayTheme.Cyberpunk));
        Assert.Null(OverlayForm.ClockDateColor(OverlayTheme.SciFi));
        foreach (var theme in Enum.GetValues<OverlayTheme>())
        {
            Assert.True(OverlayForm.ClockText(theme, t).Length <= 30);
            Assert.Equal("03:04:05", OverlayForm.ClockParts(theme, t).Time);
        }
    }

    [Theory]
    [InlineData(1, "PST 2025/12/31 20:05:06")]
    [InlineData(7, "PST 2026/06/30 20:05:06")]
    public void PacificStandardTime_UsesUtcMinusEightYearRound(int month, string expected)
    {
        var utc = new DateTimeOffset(2026, month, 1, 4, 5, 6, TimeSpan.Zero);
        Assert.Equal(expected, OverlayForm.PacificStandardTimeText(utc));
    }
}

public class ClockAlarmTests
{
    [Fact]
    public void ClockAlarm_PersistsScheduledDate()
    {
        var expected = new DateTime(2026, 12, 25, 0, 10, 30);
        var settings = AppSettings.Parse("""{"ClockAlarmAt":"2026-12-25T00:10:30"}""")!;

        Assert.Equal(expected, settings.ClockAlarmAt);
    }

    [Fact]
    public void ClockAlarm_PastTimeMovesToTomorrowAndRequiresConfirmationExceptMidnightBoundary()
    {
        var daytime = new DateTime(2026, 12, 24, 14, 30, 0);
        Assert.True(ClockAlarmSchedule.RequiresTomorrowConfirmation(daytime, 12, 0, 0));
        Assert.False(ClockAlarmSchedule.RequiresTomorrowConfirmation(daytime, 16, 0, 0));
        Assert.Equal(new DateTime(2026, 12, 25, 12, 0, 0), ClockAlarmSchedule.Target(daytime, 12, 0, 0));

        var beforeMidnight = new DateTime(2026, 12, 24, 23, 59, 0);
        Assert.False(ClockAlarmSchedule.RequiresTomorrowConfirmation(beforeMidnight, 0, 1, 0));
        Assert.Equal(new DateTime(2026, 12, 25, 0, 1, 0), ClockAlarmSchedule.Target(beforeMidnight, 0, 1, 0));
    }

    [Fact]
    public void ClockAlarm_DueOnlyAtOrAfterScheduledTime()
    {
        var target = new DateTime(2026, 12, 25, 0, 10, 0);

        Assert.False(ClockAlarmSchedule.IsDue(target, target.AddSeconds(-1)));
        Assert.True(ClockAlarmSchedule.IsDue(target, target));
        Assert.True(ClockAlarmSchedule.IsDue(target, target.AddSeconds(1)));
        Assert.False(ClockAlarmSchedule.IsDue(null, target));
    }

    [Fact]
    public void ClockAlarm_RemainingHandlesNullFutureAndPast()
    {
        var target = new DateTime(2026, 12, 25, 1, 2, 3);

        Assert.Null(ClockAlarmSchedule.Remaining(null, target));
        Assert.Equal(TimeSpan.FromSeconds(45), ClockAlarmSchedule.Remaining(target, target.AddSeconds(-45)));
        Assert.Equal(TimeSpan.Zero, ClockAlarmSchedule.Remaining(target, target));
        Assert.Equal(TimeSpan.Zero, ClockAlarmSchedule.Remaining(target, target.AddSeconds(10)));
    }

    [Theory]
    [InlineData(0, "00:00:00")]
    [InlineData(-5, "00:00:00")]
    [InlineData(0.2, "00:00:01")]
    [InlineData(59, "00:00:59")]
    [InlineData(60, "00:01:00")]
    [InlineData(3723, "01:02:03")]
    [InlineData(86399, "23:59:59")]
    [InlineData(90061, "25:01:01")]
    public void ClockAlarm_FormatsCountdownAsHhMmSs(double seconds, string expected)
    {
        Assert.Equal(expected, Format.AlarmCountdown(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void ClockAlarm_FormatsAndColorsPerTheme()
    {
        var target = new DateTime(2026, 12, 25, 22, 15, 30);
        var remaining = new TimeSpan(1, 2, 3);

        Assert.Equal("Alarm: 01:02:03 (22:15:30)", OverlayForm.ClockAlarmText(OverlayTheme.Classic, remaining, target));
        Assert.Equal("ALARM: 01:02:03 [22:15:30]", OverlayForm.ClockAlarmText(OverlayTheme.SciFi, remaining, target));
        Assert.Equal("ALARM: 01:02:03 // 22:15:30", OverlayForm.ClockAlarmText(OverlayTheme.Cyberpunk, remaining, target));

        foreach (var theme in Enum.GetValues<OverlayTheme>())
        {
            Assert.True(OverlayForm.ClockAlarmText(theme, remaining, target).Length <= OverlayWidth.DefaultChars);
            Assert.Equal(OverlayForm.ClockColor(theme), OverlayForm.ClockAlarmColor(theme, remaining));
            Assert.Equal(OverlayForm.ClockDateColor(theme), OverlayForm.ClockAlarmTargetColor(theme, remaining));

            // 残り 3 秒以下はタイマーと同じ赤、サイバーパンクの補助色も外して全体を赤にする
            Assert.Equal(System.Drawing.Color.FromArgb(255, 80, 70),
                OverlayForm.ClockAlarmColor(theme, TimeSpan.FromSeconds(3)));
            Assert.Null(OverlayForm.ClockAlarmTargetColor(theme, TimeSpan.FromSeconds(3)));
        }
    }

    [Fact]
    public void ClockAlarm_MainRowsIncludesAlarmOnlyWhenScheduled()
    {
        var selected = OverlayRows.Clock | OverlayRows.Gpu;

        Assert.Equal(selected | OverlayRows.ClockAlarm,
            OverlayMode.MainRows(DisplayMode.Selected, selected, clockInCompact: false, timer: false, clockAlarm: true));
        Assert.Equal(selected | OverlayRows.Timer | OverlayRows.ClockAlarm,
            OverlayMode.MainRows(DisplayMode.Selected, selected, clockInCompact: false, timer: true, clockAlarm: true));
        Assert.Equal(OverlayMode.CompactRows | OverlayRows.ClockAlarm,
            OverlayMode.MainRows(DisplayMode.Compact, selected, clockInCompact: false, timer: false, clockAlarm: true));
        Assert.Equal(OverlayRows.Timer | OverlayRows.ClockAlarm,
            OverlayMode.MainRows(DisplayMode.TimerOnly, selected, clockInCompact: false, timer: false, clockAlarm: true));

        Assert.False(OverlayMode.MainRows(DisplayMode.Selected, selected, clockInCompact: false, timer: true, clockAlarm: false)
            .HasFlag(OverlayRows.ClockAlarm));
        Assert.False(OverlayMode.MainRows(DisplayMode.TimerOnly, selected, clockInCompact: false, timer: false, clockAlarm: false)
            .HasFlag(OverlayRows.ClockAlarm));
    }
}

public class CpuClockTests
{
    [Fact]
    public void EffectiveGhz_IsBaseClockTimesPerformance()
    {
        // i7-9700K：基本 3600MHz でターボ中は % Processor Performance が 100 を超える（実測 127.8%）
        Assert.Equal(4.6008, SystemMonitor.EffectiveGhz(3600, 127.8)!.Value, 4);
        Assert.Equal(1.8, SystemMonitor.EffectiveGhz(3600, 50)!.Value, 6);
    }

    [Fact]
    public void EffectiveGhz_NullWhenCounterIsMissing()
    {
        Assert.Null(SystemMonitor.EffectiveGhz(0, 100));
        Assert.Null(SystemMonitor.EffectiveGhz(3600, 0));
        Assert.Null(SystemMonitor.EffectiveGhz(double.NaN, 100));
    }
}

public class CpuUtilityTests
{
    [Fact]
    public void ClampPercent_CapsAt100LikeTaskManager()
    {
        // % Processor Utility はターボ中に 100 を超える（実測 122%）。タスクマネージャーと同じく 100 で止める
        Assert.Equal(100, SystemMonitor.ClampPercent(122.6));
        Assert.Equal(54.4, SystemMonitor.ClampPercent(54.4));
        Assert.Equal(0, SystemMonitor.ClampPercent(-0.1));
        Assert.Null(SystemMonitor.ClampPercent(double.NaN));
    }
}

public class TopmostKeeperTests
{
    private static readonly Rectangle Taskbar = new(0, 1392, 3440, 48);
    private static readonly Rectangle OnTaskbar = new(2885, 1393, 229, 48); // 実際に隠れた位置

    [Fact]
    public void FindCoveringTaskbar_TaskbarAboveAndOverlapping_Found()
    {
        var above = new List<ZWindow>
        {
            new(1, "Chrome_WidgetWin_1", new Rectangle(0, 0, 800, 600)),
            new(2, "Shell_TrayWnd", Taskbar),
            new(3, "Xaml_WindowedPopupClass", new Rectangle(2800, 900, 400, 480)),
        };
        Assert.Equal(1, TopmostKeeper.FindCoveringTaskbar(above, OnTaskbar));
    }

    [Fact]
    public void FindCoveringTaskbar_NotOverlapping_None()
    {
        var above = new List<ZWindow> { new(2, "Shell_TrayWnd", Taskbar) };
        Assert.Equal(-1, TopmostKeeper.FindCoveringTaskbar(above, new Rectangle(2815, 1280, 229, 48)));
    }

    [Fact]
    public void FindCoveringTaskbar_Secondary_PicksTopmost()
    {
        var wide = new Rectangle(0, 1300, 3440, 200);
        var above = new List<ZWindow>
        {
            new(1, "Shell_SecondaryTrayWnd", wide),
            new(2, "Shell_TrayWnd", wide),
        };
        Assert.Equal(1, TopmostKeeper.FindCoveringTaskbar(above, OnTaskbar));
    }

    // Issue #20：タスクバーとオーバーレイの間に右クリックメニューが入ったとき、オーバーレイを上げるとメニューを覆う
    [Fact]
    public void FindCoveringTaskbar_OwnMenuBetween_DoesNotRaise()
    {
        var above = new List<ZWindow>
        {
            new(1, "WindowsForms10.Window.808.app.0.1", new Rectangle(2900, 1000, 250, 420), Own: true),
            new(2, "Shell_TrayWnd", Taskbar),
        };
        Assert.Equal(-1, TopmostKeeper.FindCoveringTaskbar(above, OnTaskbar));
    }

    [Fact]
    public void FindCoveringTaskbar_OwnWindowNotOverlappingOrAboveTaskbar_StillRaises()
    {
        var above = new List<ZWindow>
        {
            new(1, "WindowsForms10.Window.8.app.0.1", new Rectangle(2885, 1100, 229, 200), Own: true), // メモ欄（重ならない）
            new(2, "Shell_TrayWnd", Taskbar),
            new(3, "WindowsForms10.Window.808.app.0.1", new Rectangle(2900, 1000, 250, 420), Own: true), // タスクバーより上のメニュー
        };
        Assert.Equal(1, TopmostKeeper.FindCoveringTaskbar(above, OnTaskbar));
    }
}

public class OverlayPlacementTests
{
    private static readonly Rectangle Screen1 = new(0, 0, 3440, 1440);

    [Fact]
    public void ClampIntoArea_OnTaskbar_Kept()
    {
        // タスクバーの上も画面内なので動かさない（オーナーはタスクバーに重ねて置いて使う）
        Assert.Equal(new Point(2885, 1392), OverlayForm.ClampIntoArea(new Rectangle(2885, 1392, 229, 48), Screen1));
    }

    [Fact]
    public void ClampIntoArea_BeyondScreen_PushedBack()
    {
        Assert.Equal(new Point(3440 - 229, 1440 - 48), OverlayForm.ClampIntoArea(new Rectangle(3300, 1430, 229, 48), Screen1));
    }

    [Fact]
    public void ClampIntoArea_LeftOnRemovedMonitor_BroughtToRemainingScreen()
    {
        // 右側に置いた外部モニター（x=3440〜）を外すと、窓は残った画面の外に取り残される。最寄りの画面の端へ戻す
        Assert.Equal(new Point(3440 - 229, 1000), OverlayForm.ClampIntoArea(new Rectangle(5000, 1000, 229, 48), Screen1));
        // 左側・上側に置いていた場合（座標が負）も同じ
        Assert.Equal(new Point(0, 0), OverlayForm.ClampIntoArea(new Rectangle(-1500, -900, 229, 48), Screen1));
    }

    [Fact]
    public void ClampIntoArea_SmallerReplacementMonitor_FitsInside()
    {
        // 付け替えたモニターの解像度が小さく、元の位置が新しい画面の外になる場合
        var small = new Rectangle(3440, 0, 1920, 1080);
        Assert.Equal(new Point(3440 + 1920 - 229, 1080 - 48), OverlayForm.ClampIntoArea(new Rectangle(6500, 1392, 229, 48), small));
    }

    [Fact]
    public void HeldLocation_MonitorNotReadyYet_NotRestored()
    {
        // サインイン直後で 2 台目のモニターがまだ無い。保存位置（2 台目のタスクバーの上）へは戻さない
        var saved = new Point(3440 + 1700, 1392);
        Assert.Null(OverlayForm.HeldLocationToRestore(saved, new Point(3211, 1392), new[] { Screen1 }));
    }

    [Fact]
    public void HeldLocation_MonitorArrived_RestoredOntoTaskbar()
    {
        // モニターが揃ったら、寄せていた窓を保存位置（タスクバーの上も画面内）へ戻す
        var saved = new Point(3440 + 1700, 1392);
        var second = new Rectangle(3440, 0, 1920, 1440);
        Assert.Equal(saved, OverlayForm.HeldLocationToRestore(saved, new Point(3211, 1392), new[] { Screen1, second }));
        // すでに保存位置にいる・保留していないなら何もしない
        Assert.Null(OverlayForm.HeldLocationToRestore(saved, saved, new[] { Screen1, second }));
        Assert.Null(OverlayForm.HeldLocationToRestore(null, new Point(3211, 1392), new[] { Screen1, second }));
    }
}

public class DisplayModeTests
{
    private static readonly Rectangle Screen1 = new(0, 0, 3440, 1440);

    [Fact]
    public void Settings_DefaultIsSelectedAndUnknownValueDoesNotBreakFile()
    {
        // 前の版の settings.json にはキーが無い。更新直後は選択項目表示
        Assert.Equal(DisplayMode.Selected, AppSettings.Parse("""{"Port": 8188}""")!.GetMode());
        Assert.Equal(DisplayMode.Compact, AppSettings.Parse("""{"DisplayMode": "compact"}""")!.GetMode());
        // 書き間違えても設定ファイル全体を壊れた扱いにしない
        var typo = AppSettings.Parse("""{"DisplayMode": "mini", "Port": 9000}""")!;
        Assert.Equal(DisplayMode.Selected, typo.GetMode());
        Assert.Equal(9000, typo.Port);
    }

    [Fact]
    public void MainRows_CompactIsCpuAndMemOnly()
    {
        // 最小表示はチェックに関係なく CPU と MEM だけ（プレビューも出さない）
        var selected = OverlayRows.Gpu | OverlayRows.Preview;
        Assert.Equal(OverlayRows.Cpu | OverlayRows.Mem, OverlayMode.MainRows(DisplayMode.Compact, selected));
        Assert.Equal(selected, OverlayMode.MainRows(DisplayMode.Selected, selected));
    }

    [Fact]
    public void MainRows_CompactCanIncludeClock()
    {
        // 最小表示の時刻は ClockInCompact で決める（「表示する項目」の時刻のチェックとは別）。既定は含めない
        Assert.False(AppSettings.Parse("""{"Port": 8188}""")!.ClockInCompact);
        var selected = OverlayRows.Gpu;
        Assert.Equal(OverlayRows.Clock | OverlayRows.Cpu | OverlayRows.Mem,
            OverlayMode.MainRows(DisplayMode.Compact, selected, clockInCompact: true));
        Assert.Equal(selected, OverlayMode.MainRows(DisplayMode.Selected, selected, clockInCompact: true));
    }

    [Fact]
    public void ExpandsOnHover_DefaultOnAndCanBeTurnedOff()
    {
        // 前の版の settings.json にはキーが無い。更新しても、乗せると広がる動きを変えない
        Assert.True(AppSettings.Parse("""{"DisplayMode": "Compact"}""")!.HoverExpand);
        Assert.False(AppSettings.Parse("""{"HoverExpand": false}""")!.HoverExpand);

        Assert.True(OverlayMode.ExpandsOnHover(DisplayMode.Compact, hoverExpand: true));
        Assert.False(OverlayMode.ExpandsOnHover(DisplayMode.Compact, hoverExpand: false));
        Assert.False(OverlayMode.ExpandsOnHover(DisplayMode.Selected, hoverExpand: true)); // 選択項目表示では広げない
    }

    [Fact]
    public void Expand_OnTaskbar_GrowsUpKeepingBottomEdge()
    {
        // タスクバーの上（画面の下端）に置いた最小表示：上へ広げ、下端（CPU・MEM の位置）は動かさない
        var compact = new Rectangle(2339, 1392, 229, 48);
        Assert.Equal((1392 + 48 - 400, true), OverlayMode.Expand(compact, 400, Screen1));
    }

    [Fact]
    public void Expand_NearTop_GrowsDown_AndNeverCrossesMonitorEdge()
    {
        Assert.Equal((0, false), OverlayMode.Expand(new Rectangle(100, 0, 229, 48), 400, Screen1));

        var low = new Rectangle(0, 0, 1920, 500);
        Assert.Equal((150, true), OverlayMode.Expand(new Rectangle(0, 400, 229, 48), 298, low));
        // どちらにも入らない高さ：画面の中に押し込む（下のモニターへはみ出さない）
        var (top, _) = OverlayMode.Expand(new Rectangle(0, 300, 229, 48), 480, low);
        Assert.InRange(top, 0, 500 - 480);
    }

    [Fact]
    public void AnchorResize_KeepsBottomEdgeInLowerHalf()
    {
        // タスクバーの上の最小表示を選択項目表示にすると、下端をそろえて上へ伸ばす
        var compact = new Rectangle(2885, 1400, 229, 40);
        Assert.Equal(new Point(2885, 1440 - 500), OverlayMode.AnchorResize(compact, new Size(229, 500), Screen1));
        // 上半分にあれば上端をそろえる
        Assert.Equal(new Point(10, 10), OverlayMode.AnchorResize(new Rectangle(10, 10, 229, 40), new Size(229, 500), Screen1));
    }

    [Fact]
    public void IsDoubleClick_UsesTimeAndDistance()
    {
        var size = new Size(4, 4);
        Assert.True(OverlayMode.IsDoubleClick(1000, new Point(50, 50), 1300, new Point(51, 49), 500, size));
        Assert.False(OverlayMode.IsDoubleClick(1000, new Point(50, 50), 1600, new Point(50, 50), 500, size)); // 遅い
        Assert.False(OverlayMode.IsDoubleClick(1000, new Point(50, 50), 1200, new Point(80, 50), 500, size)); // ドラッグで動いた
    }
}

public class IoMonitorTests
{
    [Fact]
    public void Settings_DiskAndNetworkRowsHiddenByDefault()
    {
        // 更新しても、ディスクと通信量の行は勝手に増えない（オーナーの決定）
        var s = AppSettings.Parse("""{"Port": 8188}""")!;
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Disk));
        Assert.False(s.GetVisibleRows().HasFlag(OverlayRows.Net));
        Assert.Equal("", s.NetworkAdapter);

        var on = AppSettings.Parse("""{"ShowDisks": ["0 C:", "", "0 C:"], "ShowNetwork": true}""")!;
        Assert.Equal(["0 C:"], on.ShowDisks); // 空と重複は捨てる
        Assert.True(on.GetVisibleRows().HasFlag(OverlayRows.Disk | OverlayRows.Net));
        // ディスクや通信量の行は「いつも出せる行」に数えない（ディスクを外すと窓が空になるため）
        Assert.Equal(OverlayRows.Disk | OverlayRows.Queue, OverlayRowSet.Effective(OverlayRows.Disk));
    }

    [Fact]
    public void DescribeChanges_ComparesArraysByContent()
    {
        var a = AppSettings.Parse("""{"ShowDisks": ["0 C:"]}""")!;
        var b = AppSettings.Parse("""{"ShowDisks": ["0 C:"]}""")!;
        Assert.Equal("変更なし", TrayAppContext.DescribeChanges(a, b));
        b.ShowDisks = ["0 C:", "1 D:"];
        Assert.Equal("ShowDisks [0 C:] -> [0 C:, 1 D:]", TrayAppContext.DescribeChanges(a, b));
    }

    [Theory]
    [InlineData(0, "0B")]
    [InlineData(999, "999B")]
    [InlineData(1000, "1.0K")]
    [InlineData(10 * 1024, "10K")]
    [InlineData(12.3 * 1024 * 1024, "12M")]
    [InlineData(5.25 * 1024 * 1024, "5.3M")]
    [InlineData(2.0 * 1024 * 1024 * 1024 * 1024, "2048G")] // G より上は無いので G のまま
    [InlineData(-5, "0B")]
    public void Rate_FitsInFiveCharsUpToTerabyte(double bps, string expected)
    {
        Assert.Equal(expected, Format.Rate(bps));
    }

    [Fact]
    public void DiskAndAdapterNames()
    {
        Assert.Equal("C:D:", IoMonitor.DiskLabel("0 C: D:"));
        Assert.Equal("Disk2", IoMonitor.DiskLabel("2"));
        // PDH はアダプタ名の ( ) # / を置き換えたインスタンス名にする
        Assert.Equal("Intel[R] Wi-Fi 6 AX201 160MHz _2", IoMonitor.PdhInstanceName("Intel(R) Wi-Fi 6 AX201 160MHz #2"));
    }

    [Fact]
    public void ActiveTimeAndNetFraction()
    {
        Assert.Equal(25, IoMonitor.DiskActivePercent(75));
        Assert.Equal(0, IoMonitor.DiskActivePercent(103)); // % Idle Time は 100 を超えることがある
        // 1Gbps のリンクで受信 62.5MB/s（500Mbps）なら半分。送受信の多いほうで決める
        Assert.Equal(0.5, IoMonitor.NetFraction(62_500_000, 1_000, 1e9), 6);
        Assert.Equal(0, IoMonitor.NetFraction(1e6, 1e6, null)); // リンク速度が分からなければ 0
    }
}

public class AppVersionTests
{
    [Theory]
    [InlineData("1.6.0", "Ver 1.6.0")]
    [InlineData("1.6.0-2-gbb68c6a-dirty", "Ver 1.6.0-2-gbb68c6a-dirty")]
    [InlineData("1.6.0+bb68c6a0123", "Ver 1.6.0")] // ビルドのメタデータは出さない
    [InlineData("", "Ver ?")]
    [InlineData(null, "Ver ?")]
    public void MenuText_ShowsVersionWithoutMetadata(string? raw, string expected) =>
        Assert.Equal(expected, AppVersion.MenuText(raw));

    [Fact]
    public void BuiltAssembly_HasVersion()
    {
        // ビルドしたアプリに版が入っている（git が使えなければ csproj の Version、使えればタグから）
        Assert.Matches(@"^\d+\.\d+\.\d+", AppVersion.Raw);
    }
}

public class ClickCounterTests
{
    private static readonly Size Box = new(4, 4);

    [Fact]
    public void CountsDoubleAndTriple_ThenStartsOver()
    {
        var c = new ClickCounter();
        var p = new Point(100, 100);
        Assert.Equal(1, c.Press(0, p, 500, Box));
        Assert.Equal(2, c.Press(200, p, 500, Box));
        Assert.Equal(3, c.Press(400, p, 500, Box));
        Assert.Equal(1, c.Press(600, p, 500, Box)); // 4 回目は新しい 1 回目（続けてメモ欄を開閉しない）
    }

    [Fact]
    public void SlowOrMovedPress_IsNewSequence()
    {
        var c = new ClickCounter();
        var p = new Point(100, 100);
        c.Press(0, p, 500, Box);
        Assert.Equal(1, c.Press(600, p, 500, Box)); // 間が空いた
        Assert.Equal(1, c.Press(700, new Point(110, 100), 500, Box)); // 位置がずれた
    }

    [Fact]
    public void Reset_AfterConfirmedDoubleClick_DoesNotCountTriple()
    {
        // ダブルクリックを確定（表示モードを切り替え）した後の押下は、トリプルクリックにしない
        var c = new ClickCounter();
        var p = new Point(100, 100);
        c.Press(0, p, 500, Box);
        c.Press(200, p, 500, Box);
        c.Reset();
        Assert.Equal(1, c.Press(450, p, 500, Box));
    }
}

public class MemoHistoryTests
{
    private static MemoState S(string text) => new(text, text.Length, 0);

    [Fact]
    public void Typing_WithinMergeWindow_IsOneUndoStep()
    {
        var h = new MemoHistory();
        h.PushTyping(S(""), 0);
        h.PushTyping(S("a"), 300);
        h.PushTyping(S("ab"), 600);
        h.PushTyping(S("abc"), 600 + MemoHistory.TypingMergeMs + 1); // 止まってから打った
        Assert.Equal(2, h.Count);
        Assert.True(h.TryUndo(S("abcd"), out var s1));
        Assert.Equal("abc", s1.Text);
        Assert.True(h.TryUndo(s1, out var s2));
        Assert.Equal("", s2.Text);
        Assert.False(h.TryUndo(s2, out _));
    }

    [Fact]
    public void Action_IsNotMergedWithTyping()
    {
        var h = new MemoHistory();
        h.PushTyping(S(""), 0);
        h.PushAction(S("abc")); // 全消去の前
        h.PushTyping(S(""), 100); // 消した直後に打っても、全消去とまとめない
        Assert.Equal(3, h.Count);
    }

    [Fact]
    public void KeepsDefault20_DroppingOldest()
    {
        var h = new MemoHistory();
        for (int i = 0; i < 25; i++)
        {
            h.PushAction(S(i.ToString()));
        }

        Assert.Equal(MemoHistory.DefaultCapacity, h.Count);
        MemoState last = S("25");
        while (h.TryUndo(last, out var s))
        {
            last = s;
        }

        Assert.Equal("5", last.Text); // 0〜4 は捨てた
    }

    [Fact]
    public void Redo_ReappliesUndoneSteps_AndCanBeUndoneAgain()
    {
        var h = new MemoHistory();
        h.PushAction(S(""));
        h.PushAction(S("a"));
        var now = new MemoState("ab", 1, 1); // 選択範囲も戻る
        Assert.False(h.TryRedo(now, out _)); // 元に戻していなければ、やり直すものは無い

        Assert.True(h.TryUndo(now, out var s1));
        Assert.True(h.TryUndo(s1, out var s2));
        Assert.Equal("", s2.Text);

        Assert.True(h.TryRedo(s2, out var r1));
        Assert.Equal("a", r1.Text);
        Assert.True(h.TryRedo(r1, out var r2));
        Assert.Equal(now, r2);
        Assert.False(h.TryRedo(r2, out _));

        Assert.True(h.TryUndo(r2, out var again));
        Assert.Equal("a", again.Text);
    }

    [Fact]
    public void Cut_RightAfterTyping_UndoThenRedo_CutsAgain()
    {
        var h = new MemoHistory();
        h.PushTyping(S(""), 0);
        h.PushAction(S("abc")); // 打った直後にカット
        Assert.False(h.CanRedo);
        Assert.True(h.TryUndo(S(""), out var before));
        Assert.Equal("abc", before.Text);
        Assert.True(h.CanRedo);
        Assert.True(h.TryRedo(before, out var cut));
        Assert.Equal("", cut.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewChange_AfterUndo_DiscardsRedo(bool typing)
    {
        var h = new MemoHistory();
        h.PushTyping(S(""), 0);
        Assert.True(h.TryUndo(S("a"), out var s));
        if (typing)
        {
            h.PushTyping(s, 100); // 元に戻した直後の入力は、前の入力とまとめない
        }
        else
        {
            h.PushAction(s);
        }

        Assert.Equal(1, h.Count);
        Assert.False(h.TryRedo(S("b"), out _));
    }
}

public class MemoTextBoxTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void EditCommands_AreSeparateSteps_AndUndoGoesToOurHistory()
    {
        using var box = new MemoTextBox { Multiline = true, Text = "abcd" };
        _ = box.Handle;
        bool? command = null;
        int undo = 0;
        box.TextChanged += (_, _) => command = box.InEditCommand;
        box.UndoRequested += (_, _) => undo++;

        box.Select(1, 2);
        box.DeleteSelection();
        Assert.Equal("ad", box.Text);
        Assert.True(command);
        Assert.False(box.InEditCommand);

        SendMessage(box.Handle, 0x0304, IntPtr.Zero, IntPtr.Zero); // WM_UNDO
        box.Undo(); // EM_UNDO
        Assert.Equal(2, undo);
        Assert.Equal("ad", box.Text); // TextBox 自身の履歴では戻さない
    }
}

public class MemoLayoutTests
{
    private static readonly Rectangle Screen1 = new(0, 0, 1920, 1080);

    [Fact]
    public void LowerHalf_PlacesAbove_SameWidth()
    {
        // タスクバーの上に置いたオーバーレイ（画面の下端）
        var overlay = new Rectangle(1500, 1040, 250, 40);
        var (b, above) = MemoLayout.Place(overlay, 160, Screen1, MemoForm.MinHeight);
        Assert.True(above);
        Assert.Equal(new Rectangle(1500, 880, 250, 160), b);
    }

    [Fact]
    public void UpperHalf_PlacesBelow()
    {
        var overlay = new Rectangle(100, 20, 250, 100);
        var (b, above) = MemoLayout.Place(overlay, 160, Screen1, MemoForm.MinHeight);
        Assert.False(above);
        Assert.Equal(new Rectangle(100, 120, 250, 160), b);
    }

    [Fact]
    public void NoRoom_ShrinksOnWiderSide()
    {
        // どちらにも入らなければ、広いほう（下半分なら上）に入るだけ縮めて出す
        var (b, above) = MemoLayout.Place(new Rectangle(0, 500, 250, 500), 800, Screen1, MemoForm.MinHeight);
        Assert.True(above);
        Assert.Equal(new Rectangle(0, 0, 250, 500), b);
    }

    [Fact]
    public void DraggedHeight_FollowsTheFarEdge()
    {
        Assert.Equal(200, MemoLayout.DraggedHeight(160, 500, 460, above: true, MemoForm.MinHeight)); // 上の縁を上へ
        Assert.Equal(200, MemoLayout.DraggedHeight(160, 500, 540, above: false, MemoForm.MinHeight)); // 下の縁を下へ
        Assert.Equal(MemoForm.MinHeight, MemoLayout.DraggedHeight(160, 500, 900, above: true, MemoForm.MinHeight));
    }

    [Fact]
    public void ButtonRects_FromRightEdge_Leftwards()
    {
        var r = MemoLayout.ButtonRects(new Rectangle(6, 30, 240, 18), 4, 2);
        Assert.Equal(new Rectangle(228, 30, 18, 18), r[0]); // 一番右（全消去）
        Assert.Equal(new Rectangle(208, 30, 18, 18), r[1]);
        Assert.Equal(new Rectangle(168, 30, 18, 18), r[3]); // 一番左（カット）
    }

    [Fact]
    public void ButtonsNeedOwnRow_OnlyWhenTextReachesButtons()
    {
        Assert.False(MemoLayout.ButtonsNeedOwnRow(150, 168, 4)); // 余白に収まる
        Assert.True(MemoLayout.ButtonsNeedOwnRow(165, 168, 4));  // 文字にかかる → 行を足す
        Assert.True(new AppSettings().ConfirmMemoClear);  // 全消去の確認は既定で出す
    }

    [Fact]
    public void ScrollThumb_HiddenWhenAllVisible_ElseProportional()
    {
        Assert.Null(MemoLayout.ScrollThumb(0, 5, 8, 100, 12));
        Assert.Equal((0, 25), MemoLayout.ScrollThumb(0, 40, 10, 100, 12));
        Assert.Equal((75, 25), MemoLayout.ScrollThumb(30, 40, 10, 100, 12)); // 一番下
        Assert.Equal((0, 12), MemoLayout.ScrollThumb(0, 1000, 10, 100, 12)); // つまみは小さくしすぎない
        Assert.Equal(30, MemoLayout.FirstLineAt(100, 40, 10, 100, 25));
        Assert.Equal(0, MemoLayout.FirstLineAt(0, 40, 10, 100, 25));
    }

    [Fact]
    public void Height_ScalesWithOverlay_AndIsStoredAtScale1()
    {
        Assert.Equal(320, MemoLayout.ScaledHeight(160, 2.0));
        Assert.Equal(80, MemoLayout.ScaledHeight(160, 0.5));
        Assert.Equal(160, MemoLayout.BaseHeight(320, 2.0, MemoForm.MinHeight)); // 拡大中にドラッグしても倍率 1 の値で保存
        Assert.Equal(MemoForm.MinHeight, MemoLayout.BaseHeight(20, 0.5, MemoForm.MinHeight));
    }

    [Fact]
    public void Target_SelectionOrWholeText()
    {
        Assert.Equal(("bc", 1, 2), MemoLayout.Target("abcd", 1, 2));
        Assert.Equal(("abcd", 0, 4), MemoLayout.Target("abcd", 2, 0)); // 選んでいなければ全文
    }
}

public class OverlayWidthTests
{
    [Fact]
    public void Settings_DefaultAndClamp()
    {
        // 前の版の settings.json にはキーが無い。既定（0＝30 文字）のまま
        Assert.Equal(0, AppSettings.Parse("""{"Port": 8188}""")!.OverlayWidthChars);
        Assert.Equal(OverlayWidth.MinChars, AppSettings.Parse("""{"OverlayWidthChars": 3}""")!.OverlayWidthChars);
        Assert.Equal(OverlayWidth.MaxChars, AppSettings.Parse("""{"OverlayWidthChars": 999}""")!.OverlayWidthChars);
        Assert.Equal(OverlayWidth.DefaultChars, OverlayWidth.Effective(0));
        Assert.Equal(20, OverlayWidth.Effective(20));
    }

    [Fact]
    public void Drag_MovesByWholeCharsWithinRange()
    {
        // 1 文字 8px：12px 右へ動かすと 2 文字（四捨五入）、左へ大きく動かしても下限で止まる
        Assert.Equal(32, OverlayWidth.Drag(30, 12, 8));
        Assert.Equal(29, OverlayWidth.Drag(30, -5, 8));
        Assert.Equal(OverlayWidth.MinChars, OverlayWidth.Drag(30, -10_000, 8));
        Assert.Equal(OverlayWidth.MaxChars, OverlayWidth.Drag(30, 10_000, 8));
        Assert.Equal(30, OverlayWidth.Drag(30, 50, 0)); // 文字の幅が測れないときは動かさない
    }

    [Fact]
    public void RightEdge_IsOnlyTheGripWidth()
    {
        Assert.True(OverlayWidth.IsRightEdge(194, 200, 6));
        Assert.True(OverlayWidth.IsRightEdge(199, 200, 6));
        Assert.False(OverlayWidth.IsRightEdge(193, 200, 6));
        Assert.False(OverlayWidth.IsRightEdge(200, 200, 6)); // 窓の外
    }
}
public class CountdownTimerTests
{
    private static CountdownTimer Seconds(int s) => new(TimeSpan.FromSeconds(s));

    [Fact]
    public void CountsFromElapsedTime_CompletesOnce_AndKeepsCountingOver()
    {
        var t = Seconds(60);
        t.Start(1000);
        Assert.False(t.Poll(60_999));
        Assert.True(t.Poll(3_601_000)); // スリープで大きく飛んでも 1 回
        Assert.False(t.Poll(3_700_000));
        Assert.Equal("-59:00", Format.TimerTime(t.Remaining(3_601_000)));
        Assert.Equal(0, t.Fraction(3_601_000));

        t.Reset();
        Assert.False(t.IsRunning);
        Assert.Equal(TimeSpan.Zero, t.Remaining(9_999_999));
    }

    [Fact]
    public void PauseResume_KeepsElapsed_AndZeroCannotStart()
    {
        var t = Seconds(10);
        t.Start(0);
        t.Pause(4000);
        t.Start(100_000);
        Assert.Equal(TimeSpan.FromSeconds(4), t.Remaining(102_000));
        Assert.False(t.Adjust(1, 102_000)); // 動いている間は編集できない

        var zero = Seconds(0);
        zero.Start(0);
        Assert.False(zero.IsRunning);
    }

    [Fact]
    public void Adjust_CarriesUnits_NeverNegative_AndBecomesResetTarget()
    {
        var t = Seconds(3599);
        t.Unit = TimerUnit.Second;
        t.Adjust(1, 0);
        Assert.Equal("1:00:00", Format.TimerTime(t.SetTime));
        t.Unit = TimerUnit.Minute;
        t.Adjust(-1, 0);
        Assert.Equal(TimeSpan.FromSeconds(3540), t.SetTime);
        t.Unit = TimerUnit.Hour;
        t.Adjust(-5, 0);
        Assert.Equal(TimeSpan.Zero, t.SetTime);

        // 一時停止中の編集後に戻すと、最後に開始した設定へ戻る
        t = Seconds(300);
        t.Start(0);
        t.Pause(200_500);
        t.Unit = TimerUnit.Minute;
        t.Adjust(1, 200_500);
        t.Reset();
        Assert.Equal(TimeSpan.FromSeconds(300), t.SetTime);
    }

    [Fact]
    public void ResetAfterCompletion_ClearsSetTime()
    {
        var t = Seconds(10);
        t.Start(0);
        Assert.True(t.Poll(10_000));

        t.Reset();

        Assert.Equal(TimeSpan.Zero, t.SetTime);
        Assert.Equal(TimeSpan.Zero, t.Remaining(10_000));
        Assert.False(t.IsRunning);
    }

    [Fact]
    public void ResetAfterEditing_RestoresValueFromLastStart()
    {
        var t = Seconds(300);
        t.Start(0);
        t.Pause(50_000);
        t.Unit = TimerUnit.Minute;
        Assert.True(t.Adjust(2, 50_000));

        t.Reset();

        Assert.Equal(TimeSpan.FromSeconds(300), t.SetTime);
    }

    [Theory]
    [InlineData(600, 61, 0)]
    [InlineData(600, 60, 1)]
    [InlineData(600, 3, 2)]
    [InlineData(20, 3, 2)]
    [InlineData(600, -5, 2)]
    [InlineData(0, 0, 0)]
    public void Tone_RedWinsOverYellow(int set, int remaining, int expected) =>
        Assert.Equal((TimerTone)expected, CountdownTimer.Tone(TimeSpan.FromSeconds(remaining), TimeSpan.FromSeconds(set)));

    [Fact]
    public void HoldRepeat_FiresEveryHalfSecond_WithPerUnitStep()
    {
        var h = new HoldRepeat(0);
        Assert.False(h.Poll(499));
        Assert.False(h.Repeated);
        Assert.True(h.Poll(500));
        Assert.False(h.Poll(999));
        Assert.True(h.Poll(1000));
        Assert.True(h.Poll(5000)); // 遅れても 1 回だけ
        Assert.False(h.Poll(5001));
        Assert.Equal((0, 5, 10), (CountdownTimer.RepeatStep(TimerUnit.Hour),
            CountdownTimer.RepeatStep(TimerUnit.Minute), CountdownTimer.RepeatStep(TimerUnit.Second)));
    }

    [Theory]
    [InlineData(300, "05:00")]
    [InlineData(0.4, "00:01")]
    [InlineData(-0.5, "00:00")]
    [InlineData(-1, "-00:01")]
    [InlineData(-83, "-01:23")]
    [InlineData(3723, "1:02:03")]
    public void TimerTime_Format(double seconds, string expected) =>
        Assert.Equal(expected, Format.TimerTime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Layout_ButtonsAlignRight_AndKeepOneRowHeightInTallRow()
    {
        var row = new Rectangle(10, 0, 300, 60);
        var rects = TimerLayout.ButtonRects(row, 20, 1);
        Assert.Equal(row.Right, rects[^1].Right);
        Assert.All(rects, r => Assert.Equal((20, 20), (r.Height, r.Top)));
        Assert.All(rects.Zip(rects.Skip(1)), p => Assert.True(p.First.Right < p.Second.Left));
    }

    [Fact]
    public void Modes_TimerRowFollowsSettingAndFocusShowsOnlyTimer()
    {
        var selected = OverlayRows.Clock | OverlayRows.Gpu | OverlayRows.Preview;
        Assert.Equal(selected | OverlayRows.Timer, OverlayMode.MainRows(DisplayMode.Selected, selected, false, true));
        Assert.Equal(OverlayMode.CompactRows | OverlayRows.Timer, OverlayMode.MainRows(DisplayMode.Compact, selected, false, true));
        Assert.Equal(OverlayRows.Timer, OverlayMode.MainRows(DisplayMode.TimerOnly, selected));
        Assert.Equal(DisplayMode.TimerOnly, OverlayMode.Parse("TimerOnly"));

        var s = AppSettings.Parse("""{"DisplayMode":"TimerOnly","FocusReturnMode":"TimerOnly","TimerSeconds":-1}""")!;
        Assert.Equal((DisplayMode.TimerOnly, "Selected", 0), (s.GetMode(), s.FocusReturnMode, s.TimerSeconds));
        var d = new AppSettings();
        Assert.False(d.ShowTimer || d.TimerLarge || d.PulseOnQueueDone || d.PulseOnCoolDown || d.PulseOnCoolDownRemind);
    }
}

public class VisualAlertTests
{
    [Fact]
    public void Wave_PulseRisesFastAndFadesSlowly_FlashIsTwicePerSecond()
    {
        Assert.Equal(0, AlertWave.Level(AlertKind.Pulse, 0));
        Assert.Equal(1, AlertWave.Level(AlertKind.Pulse, 90), 3);
        Assert.True(AlertWave.Level(AlertKind.Pulse, 500) is > 0.1 and < 0.5);
        Assert.True(AlertWave.Level(AlertKind.Pulse, 999) < 0.01);
        Assert.Equal(AlertWave.Level(AlertKind.Pulse, 90), AlertWave.Level(AlertKind.Pulse, 1090), 6);

        Assert.Equal(1, AlertWave.Level(AlertKind.Flash, 100));
        Assert.Equal(0, AlertWave.Level(AlertKind.Flash, 400));
        Assert.Equal(1, AlertWave.Level(AlertKind.Flash, 600));
    }

    [Fact]
    public void FlashWins_DismissClearsAll_AndCompletionStillFlashes()
    {
        var a = new VisualAlert();
        a.External(0);
        a.SetCountdownWarning(true, 100);
        Assert.Equal(AlertKind.Pulse, a.Kind);
        Assert.True(a.Dismiss());
        Assert.False(a.Dismiss());
        a.SetCountdownWarning(true, 200); // 解除した警告は出し直さない
        Assert.Equal(AlertKind.None, a.Kind);

        a.TimerCompleted(3000);
        a.SetCountdownWarning(false, 3000);
        a.External(3100);
        Assert.Equal(AlertKind.Flash, a.Kind);
        a.ClearTimer(); // タイマーの操作では、ほかの通知は残る
        Assert.Equal(AlertKind.Pulse, a.Kind);
    }

    [Fact]
    public void Disabled_ShowsNothing()
    {
        var a = new VisualAlert();
        a.TimerCompleted(0);
        a.Enabled = false;
        a.External(1);
        a.SetCountdownWarning(true, 2);
        Assert.Equal(AlertKind.None, a.Kind);
        a.Enabled = true;
        a.SetCountdownWarning(false, 3);
        Assert.Equal(AlertKind.None, a.Kind);
    }

    [Fact]
    public void FiniteAlerts_ExpireIndependentlyAndOnlyAtTheirDeadline()
    {
        var a = new VisualAlert();
        a.SetDuration(3, 1000);
        a.TimerCompleted(1000);
        a.External(2000);
        Assert.Equal(4000L, a.NextExpiryMs);
        Assert.False(a.Expire(3999));
        Assert.True(a.TimerFlashActive(3999));
        Assert.False(a.TimerFlashActive(4000));
        Assert.True(a.Expire(4000));
        Assert.Equal(AlertKind.Pulse, a.Kind);
        Assert.Equal(5000L, a.NextExpiryMs);
        Assert.False(a.Expire(5000));
        Assert.Equal(AlertKind.None, a.Kind);
        Assert.Null(a.NextExpiryMs);
    }

    [Fact]
    public void ClearExternal_PreservesFlashAndCountdownWarning()
    {
        var a = new VisualAlert();
        a.External(100);
        a.TimerCompleted(200);
        a.SetCountdownWarning(true, 250);
        Assert.True(a.ClearExternal());
        Assert.False(a.ClearExternal());
        Assert.Equal(AlertKind.Flash, a.Kind);
        Assert.False(a.Expire(50000)); // 既定は永続
        a.ClearTimer();
        Assert.Equal(AlertKind.None, a.Kind);

        a.SetCountdownWarning(true, 50000);
        a.External(50100);
        Assert.True(a.ClearExternal());
        Assert.Equal(AlertKind.Pulse, a.Kind);
        a.SetCountdownWarning(false, 50200);
        Assert.Equal(AlertKind.None, a.Kind);
    }

    [Fact]
    public void NewExternalNotification_RestartsDeadlineWithoutRestartingWave()
    {
        var a = new VisualAlert();
        a.SetDuration(1, 0);
        a.External(0);
        a.External(300);
        Assert.Equal(1300L, a.NextExpiryMs);
        Assert.Equal(AlertWave.Level(AlertKind.Pulse, 390), a.Level(390));
        Assert.False(a.Expire(1000));
        Assert.Equal(AlertKind.Pulse, a.Kind);
    }

    [Fact]
    public void ChangedDuration_UsesOriginalStartAndDoesNotRestoreExpiredAlerts()
    {
        var a = new VisualAlert();
        a.TimerCompleted(0);
        a.External(2000);
        Assert.True(a.SetDuration(3, 3500));
        Assert.Equal(AlertKind.Pulse, a.Kind);
        Assert.Equal(5000L, a.NextExpiryMs);
        Assert.False(a.SetDuration(0, 5000)); // 古い期限を先に適用する
        Assert.Equal(AlertKind.None, a.Kind);
    }

    [Fact]
    public void DurationSetting_RoundTripsSupportedChoicesAndNormalizesOlderSettings()
    {
        Assert.Equal(0, AppSettings.Parse("{}")!.VisualAlertDurationSec);
        Assert.Equal(0, AppSettings.Parse("""{"VisualAlertDurationSec":2}""")!.VisualAlertDurationSec);
        foreach (int seconds in new[] { 0, 1, 3, 5, 10, 30 })
        {
            var settings = new AppSettings { VisualAlertDurationSec = seconds };
            string json = System.Text.Json.JsonSerializer.Serialize(settings);
            Assert.Equal(seconds, AppSettings.Parse(json)!.VisualAlertDurationSec);
        }
    }
}

public class AnalogClockTests
{
    [Fact]
    public void Settings_ClockStylePrecedenceAndNormalization()
    {
        var def = AppSettings.Parse("{}")!;
        Assert.Equal(ClockStyle.Normal, def.GetClockStyle());
        Assert.False(def.ClockLarge);
        Assert.False(def.ClockAnalog);

        var both = AppSettings.Parse("""{"ClockLarge": true, "ClockAnalog": true}""")!;
        Assert.Equal(ClockStyle.Analog, both.GetClockStyle());
        Assert.False(both.ClockLarge);
        Assert.True(both.ClockAnalog);

        both.SetClockStyle(ClockStyle.Large);
        Assert.Equal(ClockStyle.Large, both.GetClockStyle());
        Assert.True(both.ClockLarge);
        Assert.False(both.ClockAnalog);
    }

    [Fact]
    public void HandAngles_AndSquareRimPoints()
    {
        var (h0, m0, s0) = AnalogClock.HandAngles(new DateTime(2027, 1, 2, 12, 0, 0));
        Assert.Equal(0, h0, 4);
        Assert.Equal(0, m0, 4);
        Assert.Equal(0, s0, 4);

        var (h, m, s) = AnalogClock.HandAngles(new DateTime(2027, 1, 2, 3, 15, 30));
        Assert.Equal(97.75, h, 4);
        Assert.Equal(93.0, m, 4);
        Assert.Equal(180.0, s, 4);

        foreach (double deg in new[] { 0.0, 30.0, 45.0, 90.0, 150.0, 225.0, 300.0 })
        {
            var pt = AnalogClock.SquareRimPoint(deg, 50f);
            Assert.Equal(50f, Math.Max(Math.Abs(pt.X), Math.Abs(pt.Y)), 3);
        }
    }

    [Fact]
    public void DateParts_UsesThemeSeparatorInvariant()
    {
        var t = new DateTime(2027, 1, 2, 10, 9, 35);
        Assert.Equal(("2027", "01/02"), AnalogClock.DateParts(OverlayTheme.Classic, t));
        Assert.Equal(("2027", "01-02"), AnalogClock.DateParts(OverlayTheme.SciFi, t));
        Assert.Equal(("2027", "01.02"), AnalogClock.DateParts(OverlayTheme.Cyberpunk, t));
    }

    [Fact]
    public void Layout_PlacesSquareDialAndHidesDateWhenNarrow()
    {
        var (dial, date) = AnalogClock.Layout(new System.Drawing.RectangleF(6, 6, 226, 118), gap: 2);
        Assert.Equal(118f, dial.Width, 3);
        Assert.Equal(118f, dial.Height, 3);
        Assert.Equal(6f, dial.Left, 3);
        Assert.False(date.IsEmpty);
        Assert.Equal(100f, date.Width, 3);

        var (narrowDial, narrowDate) = AnalogClock.Layout(new System.Drawing.RectangleF(6, 6, 120, 118), gap: 2);
        Assert.Equal(118f, narrowDial.Width, 3);
        Assert.True(narrowDate.IsEmpty);
    }

    [Fact]
    public void CyberTwelveMarkers_MatchOuterFrameHazardSlope()
    {
        const float expectedSlope = -0.60f / 0.68f;
        var bars = AnalogClock.CyberTwelveMarkers(cx: 60f, topY: 10f, markerHeight: 7.5f, barWidth: 5.0f, barGap: 4.0f);
        Assert.Equal(2, bars.Length);
        foreach (var poly in bars)
        {
            Assert.Equal(4, poly.Length);
            float leftSlope = (poly[3].X - poly[0].X) / (poly[3].Y - poly[0].Y);
            float rightSlope = (poly[2].X - poly[1].X) / (poly[2].Y - poly[1].Y);
            Assert.Equal(expectedSlope, leftSlope, 4);
            Assert.Equal(expectedSlope, rightSlope, 4);
        }
    }
}
