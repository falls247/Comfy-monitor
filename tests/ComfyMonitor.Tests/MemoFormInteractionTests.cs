using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ComfyMonitor;

public class MemoFormInteractionTests
{
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, uint command);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "UI test timed out");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Hidden)!.GetValue(target)!;
    private static void Mouse(MemoTabBar bar, string method, MouseButtons button, Point p, int clicks = 1)
    {
        var pos = (IntPtr)((p.Y << 16) | (p.X & 0xffff));
        int down = button == MouseButtons.Right ? 0x204 : button == MouseButtons.Middle ? 0x207 : 0x201;
        int up = button == MouseButtons.Right ? 0x205 : button == MouseButtons.Middle ? 0x208 : 0x202;
        var flag = (IntPtr)(button == MouseButtons.Right ? 2 : button == MouseButtons.Middle ? 0x10 : 1);
        SendMessage(bar.Handle, down, flag, pos);
        SendMessage(bar.Handle, up, IntPtr.Zero, pos);
        if (method == "OnMouseDoubleClick" && clicks == 2)
        {
            SendMessage(bar.Handle, 0x203, flag, pos);
            SendMessage(bar.Handle, up, IntPtr.Zero, pos);
        }
    }
    private static MemoTabBarLayout Layout(MemoTabBar bar) => (MemoTabBarLayout)typeof(MemoTabBar).GetMethod("CurrentLayout", Hidden)!.Invoke(bar, null)!;
    private static Point Center(Rectangle rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
    private static bool Above(IntPtr upper, IntPtr lower)
    {
        for (var p = GetWindow(lower, 3); p != IntPtr.Zero; p = GetWindow(p, 3)) if (p == upper) return true;
        return false;
    }

    private static void WithForm(Action<MemoForm, OverlayForm, MemoTabs, MemoTabBar, MemoTextBox> action)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ComfyMonitor-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var seed = new MemoTabs { Tabs = [new MemoTab { Name = "first", Text = "first body" }, new MemoTab { Name = "second", Text = "second body", Markdown = true }], Selected = 1 };
            seed.Save(dir);
            using var menu = new ContextMenuStrip();
            using var overlay = new OverlayForm(new AppSettings(), menu);
            using var memo = new MemoForm(overlay, 200, 1, 1, memoDirectory: dir) { ConfirmClear = false };
            overlay.Show();
            memo.Toggle();
            Application.DoEvents();
            var tabs = Field<MemoTabs>(memo, "_tabs");
            var bar = Field<MemoTabBar>(memo, "_tabStrip");
            var box = Field<MemoTextBox>(memo, "_box");
            try { action(memo, overlay, tabs, bar, box); }
            finally { memo.CloseForExit(); overlay.Close(); }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static System.Windows.Forms.Timer DialogTimer(MemoForm memo, OverlayForm overlay, string title, Action<Form> act, Action<Exception> failed)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 30 };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == title && f.Owner == memo);
            if (dialog is null) return;
            timer.Stop();
            try
            {
                Assert.True(dialog.TopMost);
                Assert.Same(memo, dialog.Owner);
                Assert.True(overlay.CompanionUiOpen);
                Assert.True(Above(dialog.Handle, memo.Handle));
                Assert.True(Above(dialog.Handle, overlay.Handle));
                act(dialog);
            }
            catch (Exception ex) { failed(ex); dialog.DialogResult = DialogResult.Cancel; dialog.Close(); }
        };
        timer.Start();
        return timer;
    }

    [Fact]
    public void DoubleClickAndContextMenuRenameTheCorrectTabWithOwnedTopmostDialogs() => OnSta(() => WithForm((memo, overlay, tabs, bar, _) =>
    {
        Exception? error = null;
        using (DialogTimer(memo, overlay, "タブ名を変更", d => { d.Controls.OfType<TextBox>().Single().Text = "double"; d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.OK).PerformClick(); }, e => error = e))
            Mouse(bar, "OnMouseDoubleClick", MouseButtons.Left, Center(Layout(bar).Tabs[1]), 2);
        if (error != null) throw error;
        Assert.Equal("double", tabs.Tabs[1].Name);

        Mouse(bar, "OnMouseUp", MouseButtons.Right, Center(Layout(bar).Tabs[0]));
        var context = Assert.IsType<ContextMenuStrip>(memo.TabMenu);
        Assert.True(context.Visible);
        using (DialogTimer(memo, overlay, "タブ名を変更", d => { d.Controls.OfType<TextBox>().Single().Text = "right click"; d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.OK).PerformClick(); }, e => error = e))
        {
            context.Items.Cast<ToolStripItem>().Single(i => i.Text == "名前を変更").PerformClick();
            context.Close();
            Application.DoEvents();
        }
        if (error != null) throw error;
        Assert.Equal("right click", tabs.Tabs[0].Name);
        Assert.Equal("double", tabs.Tabs[1].Name);
    }));

    [Fact]
    public void DeleteAlwaysConfirmsAndBothRestorePathsRetainContentAndMarkdown() => OnSta(() => WithForm((memo, overlay, tabs, bar, box) =>
    {
        box.Text = "unsaved edit";
        Exception? error = null;
        var rect = Layout(bar).Tabs[1];
        var close = new Point(rect.Right - 5, rect.Top + rect.Height / 2);
        using (DialogTimer(memo, overlay, "タブの削除", d => d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.Cancel).PerformClick(), e => error = e))
            Mouse(bar, "OnMouseUp", MouseButtons.Left, close);
        if (error != null) throw error;
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("unsaved edit", box.Text);

        using (DialogTimer(memo, overlay, "タブの削除", d => d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.OK).PerformClick(), e => error = e))
            Mouse(bar, "OnMouseUp", MouseButtons.Left, close);
        if (error != null) throw error;
        Assert.Single(tabs.Tabs);
        var keyboard = new byte[256];
        Assert.True(GetKeyboardState(keyboard));
        var modified = (byte[])keyboard.Clone();
        modified[0x10] = 0x80; modified[0x11] = 0x80;
        try
        {
            Assert.True(SetKeyboardState(modified));
            var key = Message.Create(box.Handle, 0x100, (IntPtr)Keys.T, IntPtr.Zero);
            Assert.Equal(PreProcessControlState.MessageProcessed, box.PreProcessControlMessage(ref key));
        }
        finally { SetKeyboardState(keyboard); }
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("unsaved edit", tabs.Tabs[1].Text);
        Assert.Equal("second", tabs.Tabs[1].Name);
        Assert.True(tabs.Tabs[1].Markdown);

        using (DialogTimer(memo, overlay, "タブの削除", d => d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.Cancel).PerformClick(), e => error = e))
            Mouse(bar, "OnMouseUp", MouseButtons.Middle, Center(Layout(bar).Tabs[1]));
        if (error != null) throw error;
        Assert.Equal(2, tabs.Tabs.Count);

        Mouse(bar, "OnMouseUp", MouseButtons.Right, Center(Layout(bar).Tabs[1]));
        var context = Assert.IsType<ContextMenuStrip>(memo.TabMenu);
        using (DialogTimer(memo, overlay, "タブの削除", d => d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.Cancel).PerformClick(), e => error = e))
        {
            context.Items.Cast<ToolStripItem>().Single(i => i.Text == "削除").PerformClick();
            context.Close();
            Application.DoEvents();
        }
        if (error != null) throw error;
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("unsaved edit", tabs.Tabs[1].Text);
        Mouse(bar, "OnMouseUp", MouseButtons.Right, Center(Layout(bar).Tabs[1]));
        context = Assert.IsType<ContextMenuStrip>(memo.TabMenu);
        using (DialogTimer(memo, overlay, "タブの削除", d => d.Controls.OfType<Button>().Single(b => b.DialogResult == DialogResult.OK).PerformClick(), e => error = e))
        {
            context.Items.Cast<ToolStripItem>().Single(i => i.Text == "削除").PerformClick();
            context.Close();
            Application.DoEvents();
        }
        if (error != null) throw error;
        Assert.Single(tabs.Tabs);
        Mouse(bar, "OnMouseUp", MouseButtons.Right, Center(Layout(bar).Tabs[0]));
        context = Assert.IsType<ContextMenuStrip>(memo.TabMenu);
        var restore = context.Items.Cast<ToolStripItem>().Single(i => i.Text == "閉じたタブを復元");
        Assert.True(restore.Enabled);
        restore.PerformClick(); context.Close(); Application.DoEvents();
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("unsaved edit", tabs.Tabs[1].Text);
        Assert.True(tabs.Tabs[1].Markdown);
    }));
}
