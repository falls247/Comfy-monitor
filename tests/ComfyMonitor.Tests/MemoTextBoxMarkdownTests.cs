using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ComfyMonitor;

public class MemoTextBoxMarkdownTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IntPtr MousePoint(Point p) => (IntPtr)((p.Y << 16) | (p.X & 0xffff));

    [Theory]
    [InlineData(5, 15)]
    [InlineData(15, 5)]
    public void DragAcrossHiddenBoldDelimiter_SelectsIndividualCharacters(int from, int to)
    {
        OnSta(() =>
        {
            using var form = new Form { Size = new Size(500, 200) };
            using var box = new MemoTextBox { Dock = DockStyle.Fill, Text = "**abcdefgh** normal\nother" };
            form.Controls.Add(box);
            form.Show();
            box.Select(box.Text.Length, 0);
            box.SetMarkdown(true);
            Application.DoEvents();
            Assert.False(box.AutoWordSelection);
            Assert.Equal(IntPtr.Zero, (IntPtr)((long)SendMessage(box.Handle, 0x044E, IntPtr.Zero, IntPtr.Zero) & 1)); // EM_GETOPTIONS
            Point start = box.GetPositionFromCharIndex(from);
            Point end = box.GetPositionFromCharIndex(to);
            start.Offset(1, box.Font.Height / 2);
            end.Offset(1, box.Font.Height / 2);
            SendMessage(box.Handle, 0x0201, (IntPtr)1, MousePoint(start));
            SendMessage(box.Handle, 0x0200, (IntPtr)1, MousePoint(end));
            SendMessage(box.Handle, 0x0202, IntPtr.Zero, MousePoint(end));
            Assert.Equal(5, box.SelectionStart);
            Assert.Equal(10, box.SelectionLength);
        });
    }

    [Fact]
    public void EditingInvalidatesOldMarkerPositionsBeforeDeferredFormatting()
    {
        OnSta(() =>
        {
            using var form = new Form { Size = new Size(180, 120) };
            using var box = new MemoTextBox { Dock = DockStyle.Fill, Text = "- item\n---\ntext" };
            form.Controls.Add(box);
            form.Show();
            box.Select(box.Text.Length, 0);
            box.SetMarkdown(true);
            Application.DoEvents();
            var field = typeof(MemoTextBox).GetField("_markdownSpans", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.NotEmpty((List<MarkdownSpan>)field.GetValue(box)!);
            box.SelectedText = "more text that wraps ";
            Assert.Empty((List<MarkdownSpan>)field.GetValue(box)!);
            Application.DoEvents();
            var spans = (List<MarkdownSpan>)field.GetValue(box)!;
            Assert.Contains(spans, s => s.Start == 0 && (s.Style & MarkdownStyle.Bullet) != 0);
            Assert.Contains(spans, s => s.Start == 7 && (s.Style & MarkdownStyle.Rule) != 0);
            box.ScrollLines(2);
            box.Refresh();
        });
    }

    [Fact]
    public void ImeComposition_KeepsMarkersAndUpdatesTheirPositions()
    {
        OnSta(() =>
        {
            const string source = "- item\ntext\n---\n- [x] done";
            using var form = new Form { Size = new Size(300, 150) };
            using var box = new MemoTextBox { Dock = DockStyle.Fill, Text = source };
            form.Controls.Add(box);
            form.Show();
            box.Select(source.IndexOf('\n') + 1, 0);
            box.SetMarkdown(true);
            Application.DoEvents();
            MarkdownSpan[] original = box.GetMarkdownMarkers(box.Text).ToArray();
            Assert.Equal(3, original.Length);

            SendMessage(box.Handle, 0x010D, IntPtr.Zero, IntPtr.Zero); // WM_IME_STARTCOMPOSITION
            Assert.True(box.IsImeComposing);
            Assert.Equal(original, box.GetMarkdownMarkers(box.Text).ToArray());

            // RichEdit が未確定の入力を本文に反映したときと同じ位置変化を起こす。
            box.SelectedText = "日本語";
            string composed = box.Text;
            MarkdownSpan[] shifted = [original[0], original[1] with { Start = original[1].Start + 3 },
                original[2] with { Start = original[2].Start + 3 }];
            Assert.Equal(shifted, box.GetMarkdownMarkers(composed).ToArray());
            Assert.Empty(box.GetMarkdownMarkers("x" + composed));

            box.Select(0, 0);
            box.RefreshMarkdownStyle();
            Assert.Equal(shifted, box.GetMarkdownMarkers(composed).ToArray());

            SendMessage(box.Handle, 0x010E, IntPtr.Zero, IntPtr.Zero); // WM_IME_ENDCOMPOSITION
            Application.DoEvents();
            Assert.False(box.IsImeComposing);
            Assert.Equal(shifted[1..], box.GetMarkdownMarkers(box.Text).ToArray());
        });
    }

    [Fact]
    public void CheckboxBounds_CentersVerticallyInLineHeightAndFitsBeforeBody()
    {
        var rect = MemoTextBox.CheckboxBounds(new Point(4, 36), fontHeight: 27, lineHeight: 36, bodyX: 26);
        float expectedMid = 36 + 36 * 0.52f;
        Assert.Equal(expectedMid, rect.Y + rect.Height / 2f, 2);
        Assert.True(rect.Left > 4);
        Assert.True(rect.Right <= 26);
    }

    [Theory]
    [InlineData("[] item", 0, 3, 0)]
    [InlineData("[ ] item", 0, 4, 0)]
    [InlineData("- [ ] item", 0, 6, 2)]
    [InlineData("  - [x] item", 0, 8, 4)]
    public void CheckboxMarkerStart_PointsToOpeningBracket(string line, int start, int length, int expected)
    {
        Assert.Equal(expected, MemoTextBox.CheckboxMarkerStart(line, new MarkdownSpan(start, length, MarkdownStyle.Checkbox)));
    }

    [Fact]
    public void BaseFontSizePoints_PreventsDoubleDpiScalingInRichEdit()
    {
        OnSta(() =>
        {
            using var form = new Form { Size = new Size(500, 200) };
            using var scaled = new Font("Yu Gothic UI", 14.875f);
            using var box = new MemoTextBox { Dock = DockStyle.Fill, Font = scaled, BaseFontSizePoints = 11.9f, Text = "なんか文字でかい\n[] jire\n- [ ] todo" };
            form.Controls.Add(box);
            form.Show();
            box.ZoomFactor = 1.5f;
            box.SetMarkdown(true);
            Application.DoEvents();
            Assert.Equal(1f, box.ZoomFactor, 3);
            int width = box.GetPositionFromCharIndex(8).X - box.GetPositionFromCharIndex(0).X;
            using var baselineBox = new MemoTextBox { Dock = DockStyle.Fill, Font = new Font("Yu Gothic UI", 11.9f), BaseFontSizePoints = 11.9f, Text = "なんか文字でかい\n[] jire\n- [ ] todo" };
            form.Controls.Add(baselineBox);
            baselineBox.SetMarkdown(false);
            Application.DoEvents();
            int expectedWidth = baselineBox.GetPositionFromCharIndex(8).X - baselineBox.GetPositionFromCharIndex(0).X;
            Assert.Equal(expectedWidth, width);
            baselineBox.Font.Dispose();
        });
    }

    [Fact]
    public void CheckboxPrefix_UsesSameFontAndCompactGap()
    {
        OnSta(() =>
        {
            using var form = new Form { Size = new Size(500, 200) };
            using var box = new MemoTextBox { Dock = DockStyle.Fill, Font = new Font("Yu Gothic UI", 11.9f), BaseFontSizePoints = 11.9f, Text = "[] jire\n[ ] nannka\n- [ ] todo\nend" };
            form.Controls.Add(box);
            form.Show();
            box.Select(box.Text.Length, 0);
            box.SetMarkdown(true);
            Application.DoEvents();
            int emptyGap = box.GetPositionFromCharIndex(3).X - box.GetPositionFromCharIndex(0).X;
            int spaceGap = box.GetPositionFromCharIndex(12).X - box.GetPositionFromCharIndex(8).X;
            int bulletGap = box.GetPositionFromCharIndex(25).X - box.GetPositionFromCharIndex(19).X;
            Assert.True(emptyGap < 25, $"[] gap too wide: {emptyGap}");
            Assert.True(spaceGap < 28, $"[ ] gap too wide: {spaceGap}");
            Assert.Equal(spaceGap, bulletGap); // "- " が隠れて "[ ] " と同じ幅になる
            box.Font.Dispose();
        });
    }
}
