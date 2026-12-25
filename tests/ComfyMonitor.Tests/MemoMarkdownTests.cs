using System.Threading;
using ComfyMonitor;

public class MemoMarkdownTests
{
    [Fact]
    public void RichEdit_PreservesScrollDuringTextAndFormattingChanges()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var box = new MemoTextBox { Width = 250, Height = 100, Multiline = true };
                box.CreateControl();
                box.Text = string.Join("\n", Enumerable.Range(0, 100).Select(i => $"line {i}"));
                box.Select(box.TextLength, 0);
                box.SetScrollPosition(new System.Drawing.Point(0, 400));
                var before = box.GetScrollPosition();
                Assert.True(before.Y > 0);
                Assert.True(MemoMarkdown.TryToggleBold(box.Text, box.SelectionStart - 4, 4, out var changed, out int start, out int length));
                box.PreserveScroll(() => { box.Text = changed; box.Select(start, length); });
                Assert.Equal(before, box.GetScrollPosition());
                box.SetMarkdown(true);
                Assert.Equal(before, box.GetScrollPosition());
                Assert.Equal(4, box.SelectionLength);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error != null) throw error;
    }
    [Theory]
    [InlineData(12)]
    [InlineData(18)]
    [InlineData(30)]
    [InlineData(48)]
    public void MdLabel_FitsOnOneLineAtDifferentScales(int size)
    {
        using var bitmap = new System.Drawing.Bitmap(100, 100);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        float fontSize = OverlayForm.MarkdownLabelFontSize(graphics, size, size);
        using var font = new System.Drawing.Font("Yu Gothic UI", fontSize, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
        using var format = new System.Drawing.StringFormat(System.Drawing.StringFormat.GenericTypographic) { FormatFlags = System.Drawing.StringFormatFlags.NoWrap };
        Assert.True(graphics.MeasureString("MD", font, int.MaxValue, format).Width <= size - 3);
        var buttons = MemoLayout.ButtonRects(new System.Drawing.Rectangle(0, 0, 400, size), 5, 2);
        Assert.True(buttons[4].Right < buttons[3].Left);
        Assert.True(buttons[4].Contains(buttons[4].Left + 1, buttons[4].Top + 1));
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct TestCharFormat
    {
        public uint Size, Mask, Effects;
        public int Height, Offset, TextColor;
        public byte CharacterSet, Pitch;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string Face;
        public ushort Weight;
        public short Spacing;
        public uint BackColor, Locale, Reserved;
        public short Style;
        public ushort Kerning;
        public byte Underline, Animation, Author, UnderlineColor;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr GetFormat(IntPtr handle, int message, int selection, ref TestCharFormat format);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] state);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    [Fact]
    public void RichEdit_ShiftLeftExtendsReverseSelectionWithoutFormatting()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var original = new byte[256];
            try
            {
                GetKeyboardState(original);
                using var box = new MemoTextBox();
                box.CreateControl();
                box.Text = "**bold**\nabcdef";
                box.Select(box.TextLength, 0);
                box.SetMarkdown(true);
                System.Windows.Forms.Application.DoEvents();
                int selectionEvents = 0;
                box.SelectionChanged += (_, _) => selectionEvents++;
                box.Select(box.TextLength - 2, 1);
                System.Windows.Forms.Application.DoEvents();
                Assert.Equal(1, selectionEvents);
                box.Select(box.TextLength, 0);
                System.Windows.Forms.Application.DoEvents();
                var keys = (byte[])original.Clone();
                keys[0x10] = 0x80; keys[0xA0] = 0x80;
                Assert.True(SetKeyboardState(keys));
                SendMessage(box.Handle, 0x0100, (IntPtr)0x25, IntPtr.Zero);
                System.Windows.Forms.Application.DoEvents();
                SendMessage(box.Handle, 0x0100, (IntPtr)0x25, IntPtr.Zero);
                Assert.Equal(2, box.SelectionLength);
                Assert.Equal("ef", box.SelectedText);
                box.Select(10, 0); // 改行の直後から前の行へ逆方向に選ぶ
                SendMessage(box.Handle, 0x0100, (IntPtr)0x25, IntPtr.Zero);
                SendMessage(box.Handle, 0x0100, (IntPtr)0x25, IntPtr.Zero);
                keys[0x10] = 0; keys[0xA0] = 0;
                Assert.True(SetKeyboardState(keys));
                SendMessage(box.Handle, 0x0101, (IntPtr)0x10, IntPtr.Zero);
                System.Windows.Forms.Application.DoEvents();
                int selectedBefore = box.SelectionLength;
                keys[0x10] = 0x80; keys[0xA0] = 0x80;
                Assert.True(SetKeyboardState(keys));
                SendMessage(box.Handle, 0x0100, (IntPtr)0x25, IntPtr.Zero);
                Assert.True(box.SelectionLength > selectedBefore);
            }
            catch (Exception e) { error = e; }
            finally { SetKeyboardState(original); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error != null) throw error;
    }

    [Fact]
    public void RichEdit_HidesMarkersAndCopiesSource()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var box = new MemoTextBox();
                box.CreateControl();
                box.Text = "**bold**\nedit";
                box.Select(box.TextLength, 0);
                box.SetMarkdown(true);
                box.Select(0, 2);
                var format = new TestCharFormat { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TestCharFormat>(), Face = "" };
                GetFormat(box.Handle, 0x043A, 1, ref format); // EM_GETCHARFORMAT, SCF_SELECTION
                Assert.True((format.Effects & 0x100) != 0, $"hidden effect missing: {format.Effects:X}");
                Assert.Equal(box.GetPositionFromCharIndex(0).X, box.GetPositionFromCharIndex(2).X);
                string copied = "";
                box.WriteClipboard = s => copied = s;
                box.Select(0, 8);
                SendMessage(box.Handle, 0x0301, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal("**bold**", copied);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error != null) throw error;
    }

    [Fact]
    public void ActiveLines_IsStableForSelectionsWithinSameLine()
    {
        const string text = "one\ntwo\nthree";
        Assert.Equal(MemoTextBox.ActiveLines(text, 5, 0), MemoTextBox.ActiveLines(text, 4, 3));
        Assert.NotEqual(MemoTextBox.ActiveLines(text, 5, 0), MemoTextBox.ActiveLines(text, 2, 3));
    }
    [Theory]
    [InlineData("abc", 0, 3, "**abc**", 2, 3)]
    [InlineData("**abc**", 2, 3, "abc", 0, 3)]
    [InlineData("**abc**", 0, 7, "abc", 0, 3)]
    [InlineData("one two", 4, 3, "one **two**", 6, 3)]
    public void ToggleBold_PreservesSelection(string input, int start, int length, string expected, int expectedStart, int expectedLength)
    {
        Assert.True(MemoMarkdown.TryToggleBold(input, start, length, out var output, out int actualStart, out int actualLength));
        Assert.Equal(expected, output);
        Assert.Equal(expectedStart, actualStart);
        Assert.Equal(expectedLength, actualLength);
    }

    [Fact]
    public void ToggleBold_RequiresSelection()
    {
        Assert.False(MemoMarkdown.TryToggleBold("abc", 1, 0, out _, out _, out _));
    }
    [Theory]
    [InlineData("- item", 6, "- item\n- ")]
    [InlineData("  * word", 5, "  * w\n  * ord")]
    [InlineData("+ item", 6, "+ item\n+ ")]
    [InlineData("- [x] done", 10, "- [x] done\n- [ ] ")]
    [InlineData("[X] done", 8, "[X] done\n[ ] ")]
    [InlineData("[] task", 7, "[] task\n[] ")]
    [InlineData("  1. task", 9, "  1. task\n  2. ")]
    [InlineData("- [ ] ", 6, "")]
    [InlineData("  1. ", 5, "")]
    public void ContinueList_InsertsNextMarkerOrEndsEmpty(string source, int caret, string expected)
    {
        Assert.True(MemoMarkdown.TryContinueList(source, caret, out var result, out int newCaret));
        Assert.Equal(expected, result);
        Assert.InRange(newCaret, 0, result.Length);
    }

    [Fact]
    public void ContinueList_DoesNotChangeOrdinaryTextOrMarkerInProgress()
    {
        Assert.False(MemoMarkdown.TryContinueList("ordinary", 8, out _, out _));
        Assert.False(MemoMarkdown.TryContinueList("- item", 1, out _, out _));
    }
    [Fact]
    public void Parse_LeavesSelectedLinesRaw_AndDecoratesOtherLines()
    {
        const string text = "# Title\n**bold** and *italic*\n> quote\nedit";
        var spans = MemoMarkdown.Parse(text, text.IndexOf("edit"), 0);
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Hidden && text.Substring(s.Start, s.Length) == "# ");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Bold && text.Substring(s.Start, s.Length) == "bold");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Italic && text.Substring(s.Start, s.Length) == "italic");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Quote && text.Substring(s.Start, s.Length) == "quote");
        Assert.Empty(MemoMarkdown.Parse(text, 0, text.Length));
    }

    [Fact]
    public void Parse_RecognizesSupportedInlineAndBlocks()
    {
        const string text = "~~strike~~ `code`\n- [x] task\n---\nediting";
        var spans = MemoMarkdown.Parse(text, text.Length, 0);
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Strike && text.Substring(s.Start, s.Length) == "strike");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Code && text.Substring(s.Start, s.Length) == "code");
        Assert.Contains(spans, s => s.Style == (MarkdownStyle.Checkbox | MarkdownStyle.Checked) && text.Substring(s.Start, s.Length) == "- [x] ");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Rule && text.Substring(s.Start, s.Length) == "---");
    }

    [Fact]
    public void Parse_MarkersAndSelectedLines()
    {
        const string text = "---\n***\n___\n- one\n* two\n+ three\n1. four\n- [ ] todo\n- [x] done\nedit";
        var spans = MemoMarkdown.Parse(text, text.Length, 0);
        Assert.Equal(3, spans.Count(s => s.Style == MarkdownStyle.Rule));
        Assert.Equal(3, spans.Count(s => s.Style == MarkdownStyle.Bullet));
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Bold && text.Substring(s.Start, s.Length) == "1. ");
        Assert.Contains(spans, s => s.Style == MarkdownStyle.Checkbox);
        Assert.Contains(spans, s => s.Style == (MarkdownStyle.Checked | MarkdownStyle.Strike));
        int selected = text.IndexOf("- [ ]");
        Assert.DoesNotContain(MemoMarkdown.Parse(text, selected, 0), s => s.Start == selected);
    }

    [Theory]
    [InlineData("- [ ] task\nedit", "- [x] task\nedit")]
    [InlineData("  * [x] task\nedit", "  * [ ] task\nedit")]
    [InlineData("+ [X] task\nedit", "+ [ ] task\nedit")]
    [InlineData("[] task\nedit", "[x] task\nedit")]
    [InlineData("[ ] task\nedit", "[x] task\nedit")]
    [InlineData("- [] task\nedit", "- [x] task\nedit")]
    [InlineData("[x] task\nedit", "[ ] task\nedit")]
    public void ToggleCheckbox_PreservesSourceAndSupportsUndo(string text, string expected)
    {
        var span = Assert.Single(MemoMarkdown.Parse(text, text.Length, 0), s => (s.Style & MarkdownStyle.Checkbox) != 0);
        Assert.True(MemoMarkdown.TryToggleCheckbox(text, span, out var changed));
        Assert.Equal(expected, changed);
        var history = new MemoHistory();
        history.PushAction(new MemoState(text, text.Length, 0));
        Assert.True(history.TryUndo(new MemoState(changed, changed.Length, 0), out var restored));
        Assert.Equal(text, restored.Text);
        Assert.True(history.TryRedo(restored, out var redone));
        Assert.Equal(expected, redone.Text);
    }

    [Fact]
    public void MarkdownActiveColors_AreDistinctForAllThemes()
    {
        Assert.Equal(System.Drawing.Color.Gold, OverlayForm.MarkdownActiveColor(OverlayTheme.Classic));
        Assert.Equal(System.Drawing.Color.Turquoise, OverlayForm.MarkdownActiveColor(OverlayTheme.SciFi));
        Assert.Equal(System.Drawing.Color.HotPink, OverlayForm.MarkdownActiveColor(OverlayTheme.Cyberpunk));
    }

    [Fact]
    public void CheckboxHitBounds_MatchDrawnMarker()
    {
        var bounds = MemoTextBox.CheckboxBounds(new System.Drawing.Point(10, 20), 20);
        Assert.True(bounds.Contains(15, 31));
        Assert.False(bounds.Contains(50, 31));
        Assert.False(MemoMarkdown.TryToggleCheckbox("ordinary text", new MarkdownSpan(0, 4, MarkdownStyle.Checkbox), out _));
    }

    [Fact]
    public void RichTextFormatting_PreservesRawTextAndSelection()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var box = new MemoTextBox();
                box.CreateControl();
                box.Text = "# heading\n**bold**\nediting";
                box.Select(box.TextLength, 0);
                box.SetMarkdown(true);
                Assert.Equal("# heading\n**bold**\nediting", box.Text);
                Assert.Equal(box.TextLength, box.SelectionStart);
                box.SetMarkdown(false);
                Assert.Equal("# heading\n**bold**\nediting", box.Text);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void CopyHiddenText_UsesMarkdownSource()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var box = new MemoTextBox();
                string copied = "";
                box.WriteClipboard = value => copied = value;
                box.CreateControl();
                box.Text = "**bold**\nend";
                box.Select(box.TextLength, 0);
                box.SetMarkdown(true);
                box.Select(0, 8);
                SendMessage(box.Handle, 0x0301, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal("**bold**", copied);
                SendMessage(box.Handle, 0x0300, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal("**bold**", copied);
                Assert.Equal("\nend", box.Text);
                box.Select(1, 3);
                box.WriteClipboard = _ => throw new System.Runtime.InteropServices.ExternalException();
                SendMessage(box.Handle, 0x0300, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal("\nend", box.Text);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw error;
    }
}
