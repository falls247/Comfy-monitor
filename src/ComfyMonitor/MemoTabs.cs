using System.Text.Json;
using System.Text.Json.Serialization;

namespace ComfyMonitor;

internal sealed class MemoTab
{
    public string Name { get; set; } = "メモ";
    public string Text { get; set; } = "";
    public bool Markdown { get; set; }
    [JsonIgnore] public MemoHistory History { get; } = new();
    [JsonIgnore] public MemoState State { get; set; }
    [JsonIgnore] public Point Scroll { get; set; }
    [JsonIgnore] public double EditorScroll { get; set; }
    [JsonIgnore] public int EditorAnchor { get; set; }
    [JsonIgnore] public int EditorHead { get; set; }
}

internal sealed class MemoTabs
{
    public List<MemoTab> Tabs { get; set; } = [];
    public int Selected { get; set; }

    internal static MemoTabs Load(string directory, bool markdown)
    {
        string path = Path.Combine(directory, "memos.json");
        if (File.Exists(path))
        {
            var data = JsonSerializer.Deserialize<MemoTabs>(File.ReadAllText(path))
                ?? throw new InvalidDataException("メモデータが空です。");
            if (data.Tabs is null || data.Tabs.Count == 0 || data.Tabs.Any(t => t is null || t.Name is null || t.Text is null))
                throw new InvalidDataException("メモデータの形式が不正です。");
            data.Selected = Math.Clamp(data.Selected, 0, data.Tabs.Count - 1);
            return data;
        }
        string legacy = Path.Combine(directory, "memo.txt");
        return new MemoTabs { Tabs = [new MemoTab { Text = File.Exists(legacy) ? File.ReadAllText(legacy) : "", Markdown = markdown }] };
    }

    internal void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "memos.json");
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this));
        File.Move(tmp, path, overwrite: true);
    }
}
