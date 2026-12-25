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
}
