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
    [Theory]
    [InlineData(1.0, 120, 1.1)]
    [InlineData(1.0, -120, 0.91)]
    [InlineData(2.9, 240, 3.0)]   // 上限で止まる
    [InlineData(0.62, -120, 0.6)] // 下限で止まる
    public void NextScale_StepsAndClamps(double current, int delta, double expected)
    {
        Assert.Equal(expected, OverlayForm.NextScale(current, delta), 2);
    }
}
