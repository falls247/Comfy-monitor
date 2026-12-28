using ComfyMonitor;
using Xunit;

namespace ComfyMonitor.Tests;

public class MemoEditorSessionTests
{
    [Fact]
    public void NewSessionRejectsOldMessagesAndResetsSequence()
    {
        var session = new MemoEditorSession();
        session.Reset();
        string old = session.Id!;
        Assert.True(session.Accept(4, false));
        Assert.False(session.Accept(3, false));
        Assert.False(session.Accept(4, false));
        Assert.True(session.Accept(4, true));
        session.Reset();
        Assert.False(session.IsCurrent(old));
        Assert.True(session.IsCurrent(session.Id));
        Assert.True(session.Accept(1, false));
    }
    [Theory]
    [InlineData("one\r\ntwo", "one\ntwo")]
    [InlineData("one\rtwo", "one\ntwo")]
    [InlineData("one\ntwo", "one\ntwo")]
    public void NormalizeEditorTextUsesLf(string source, string expected)
    {
        Assert.Equal(expected, MemoForm.NormalizeEditorText(source));
    }
}
