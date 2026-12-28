using System.Text.RegularExpressions;

namespace ComfyMonitor;

[Flags]
internal enum MarkdownStyle { None = 0, Bold = 1, Italic = 2, Strike = 4, Code = 8, Heading = 16, Quote = 32, Hidden = 64, Bullet = 128, Checkbox = 256, Checked = 512, Rule = 1024 }
internal readonly record struct MarkdownSpan(int Start, int Length, MarkdownStyle Style);

// 書式は原文の UTF-16 位置で返す。編集行と選択行は原文のままにする。
internal static class MemoMarkdown
{
    internal static bool TryToggleBold(string text, int start, int length, out string result, out int newStart, out int newLength)
    {
        result = text; newStart = start; newLength = length;
        if (start < 0 || length <= 0 || start > text.Length - length) return false;
        if (length >= 4 && text.AsSpan(start, 2).SequenceEqual("**") && text.AsSpan(start + length - 2, 2).SequenceEqual("**"))
        {
            result = text.Remove(start + length - 2, 2).Remove(start, 2);
            newLength = length - 4;
        }
        else if (start >= 2 && start + length + 2 <= text.Length && text.AsSpan(start - 2, 2).SequenceEqual("**") && text.AsSpan(start + length, 2).SequenceEqual("**"))
        {
            result = text.Remove(start + length, 2).Remove(start - 2, 2);
            newStart = start - 2;
        }
        else
        {
            result = text.Insert(start + length, "**").Insert(start, "**");
            newStart = start + 2;
        }
        return true;
    }
    private static readonly Regex Continuation = new(@"^(?<indent>[ \t]*)(?:(?<bullet>[-+*])[ \t]+)?(?<check>\[[ xX]?\])(?<space>[ \t]+)|^(?<indent>[ \t]*)(?:(?<bullet>[-+*])|(?<number>[0-9]+)\.)(?<space>[ \t]+)", RegexOptions.Compiled);

    internal static bool TryContinueList(string text, int caret, out string result, out int newCaret)
    {
        result = text;
        newCaret = caret;
        if (caret < 0 || caret > text.Length) return false;
        int start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        int end = text.IndexOf('\n', caret);
        if (end < 0) end = text.Length;
        int contentEnd = end > start && text[end - 1] == '\r' ? end - 1 : end;
        var match = Continuation.Match(text.Substring(start, contentEnd - start));
        if (!match.Success || caret < start + match.Length) return false;
        if (string.IsNullOrWhiteSpace(text.Substring(start + match.Length, contentEnd - start - match.Length)))
        {
            result = text.Remove(start, contentEnd - start);
            newCaret = start;
            return true;
        }
        string marker;
        if (match.Groups["check"].Success)
        {
            string check = match.Groups["check"].Value == "[]" ? "[]" : "[ ]";
            marker = match.Groups["indent"].Value + (match.Groups["bullet"].Success ? match.Groups["bullet"].Value + " " : "") + check + match.Groups["space"].Value;
        }
        else if (match.Groups["number"].Success)
        {
            if (!long.TryParse(match.Groups["number"].Value, out long number) || number == long.MaxValue) return false;
            marker = match.Groups["indent"].Value + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + match.Groups["space"].Value;
        }
        else marker = match.Groups["indent"].Value + match.Groups["bullet"].Value + match.Groups["space"].Value;
        string insertion = "\n" + marker;
        result = text.Insert(caret, insertion);
        newCaret = caret + insertion.Length;
        return true;
    }
    public static bool TryToggleCheckbox(string text, MarkdownSpan span, out string result)
    {
        result = text;
        if ((span.Style & MarkdownStyle.Checkbox) == 0 || span.Start < 0 || span.Length <= 0 || span.Start > text.Length - span.Length) return false;
        string prefix = text.Substring(span.Start, span.Length);
        var match = Regex.Match(prefix, @"^ {0,3}(?:[-+*][ \t]+)?\[(?<state>[ xX]?)\][ \t]*$");
        if (!match.Success) return false;
        var state = match.Groups["state"];
        int position = span.Start + state.Index;
        string next = state.Length == 0 || state.Value == " " ? "x" : " ";
        result = text.Remove(position, state.Length).Insert(position, next);
        return true;
    }
    private static readonly Regex Block = new(@"^(?<prefix> {0,3}(?:(?<heading>#{1,6})[ \t]+|(?<quote>>[ \t]?)|(?<list>(?:[-+*][ \t]+)?\[[ xX]?\][ \t]+|[-+*][ \t]+|\d+[.)][ \t]+)|(?<rule>(?:-{3,}|\*{3,}|_{3,})[ \t]*$)))", RegexOptions.Compiled);
    private static readonly Regex Inline = new(@"(?<bold>\*\*[^*\r\n]+\*\*|__[^_\r\n]+__)|(?<strike>~~[^~\r\n]+~~)|(?<code>`[^`\r\n]+`)|(?<italic>\*[^*\r\n]+\*|_[^_\r\n]+_)", RegexOptions.Compiled);

    public static List<MarkdownSpan> Parse(string text, int selectionStart, int selectionLength)
    {
        var result = new List<MarkdownSpan>();
        int endSelection = selectionStart + selectionLength;
        int start = 0;
        while (start <= text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            int contentEnd = end > start && text[end - 1] == '\r' ? end - 1 : end;
            bool active = selectionLength == 0 ? selectionStart >= start && selectionStart <= end : selectionStart <= end && endSelection > start;
            if (!active)
            {
                string line = text.Substring(start, contentEnd - start);
                var block = Block.Match(line);
                bool completedTask = false;
                if (block.Success)
                {
                    var prefix = block.Groups["prefix"];
                    if (block.Groups["heading"].Success)
                    {
                        result.Add(new(start, prefix.Length, MarkdownStyle.Hidden));
                        result.Add(new(start + prefix.Length, line.Length - prefix.Length, MarkdownStyle.Heading | MarkdownStyle.Bold));
                    }
                    else if (block.Groups["quote"].Success)
                    {
                        result.Add(new(start, prefix.Length, MarkdownStyle.Hidden));
                        result.Add(new(start + prefix.Length, line.Length - prefix.Length, MarkdownStyle.Quote));
                    }
                    else if (block.Groups["list"].Success)
                    {
                        string marker = prefix.Value.TrimStart();
                        bool checkbox = Regex.IsMatch(marker, @"^(?:[-+*][ \t]+)?\[[ xX]?\]");
                        completedTask = checkbox && Regex.IsMatch(marker, @"\[[xX]\]");
                        if (checkbox)
                        {
                            result.Add(new(start, prefix.Length, MarkdownStyle.Checkbox | (completedTask ? MarkdownStyle.Checked : 0)));
                            if (completedTask) result.Add(new(start + prefix.Length, line.Length - prefix.Length, MarkdownStyle.Checked | MarkdownStyle.Strike));
                        }
                        else if (marker.Length > 0 && "-+*".Contains(marker[0]))
                            result.Add(new(start, prefix.Length, MarkdownStyle.Bullet));
                        else result.Add(new(start, prefix.Length, MarkdownStyle.Bold));
                    }
                    else if (block.Groups["rule"].Success)
                        result.Add(new(start, line.Length, MarkdownStyle.Rule));
                }
                foreach (Match m in Inline.Matches(line))
                {
                    if (block.Success && m.Index < block.Length) continue;
                    int marker = m.Groups["bold"].Success || m.Groups["strike"].Success ? 2 : 1;
                    var style = m.Groups["bold"].Success ? MarkdownStyle.Bold : m.Groups["strike"].Success ? MarkdownStyle.Strike : m.Groups["code"].Success ? MarkdownStyle.Code : MarkdownStyle.Italic;
                    if (completedTask) style |= MarkdownStyle.Checked | MarkdownStyle.Strike;
                    result.Add(new(start + m.Index, marker, MarkdownStyle.Hidden));
                    result.Add(new(start + m.Index + marker, m.Length - marker * 2, style));
                    result.Add(new(start + m.Index + m.Length - marker, marker, MarkdownStyle.Hidden));
                }
            }
            if (end == text.Length) break;
            start = end + 1;
        }
        return result;
    }
}
