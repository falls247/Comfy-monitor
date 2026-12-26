using ComfyMonitor;

public class MemoTabsTests
{
    [Fact]
    public void LegacyMemoIsImportedWithoutChangingOriginalAndRoundTrips()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "memo.txt");
            File.WriteAllText(path, "旧メモ\n本文");
            var data = MemoTabs.Load(dir, true);
            Assert.Equal("旧メモ\n本文", Assert.Single(data.Tabs).Text);
            Assert.True(data.Tabs[0].Markdown);
            data.Tabs.Add(new MemoTab { Name = "二つ目", Text = "別の内容" });
            data.Selected = 1;
            data.Save(dir);
            var loaded = MemoTabs.Load(dir, false);
            Assert.Equal(1, loaded.Selected);
            Assert.Equal("別の内容", loaded.Tabs[1].Text);
            Assert.True(loaded.Tabs[0].Markdown);
            Assert.Equal("旧メモ\n本文", File.ReadAllText(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void InvalidStoredDataDoesNotFallBackToEmptyMemo()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "memos.json"), "not json");
            Assert.Throws<System.Text.Json.JsonException>(() => MemoTabs.Load(dir, false));
            Assert.Equal("not json", File.ReadAllText(Path.Combine(dir, "memos.json")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
