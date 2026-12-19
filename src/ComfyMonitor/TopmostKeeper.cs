using System.Runtime.InteropServices;
using System.Text;

namespace ComfyMonitor;

/// <summary>重なり順で、あるウィンドウより上にあるウィンドウ 1 つ分の情報。Own は自分のプロセスの窓（右クリックメニュー・ツールチップ・メモ欄など）。</summary>
internal readonly record struct ZWindow(IntPtr Handle, string ClassName, Rectangle Bounds, bool Own = false);

/// <summary>
/// オーバーレイをタスクバーの上に重ねて置いたとき、タスクバーの下に隠れないようにする。
/// タスクバーもオーバーレイも TopMost なので、2 つの上下は最後に前へ出た方で決まる。
/// ブラウザなどを操作して前面のウィンドウが変わると、タスクバーが前に出てオーバーレイを隠すことがある。
/// 前面のウィンドウが変わったとき（WinEvent）と一定間隔（Timer）で重なり順を調べ、
/// オーバーレイに重なるタスクバーが上にあれば、オーバーレイをそのタスクバーのすぐ上へ移す。
/// 最前面（HWND_TOPMOST）へは移さないので、タスクバーから開いた画面（カレンダー・通知など）は隠さない。
/// 右クリックメニューを開いている間は動かさない。メニューは TopMost の別窓で、タスクバーとオーバーレイの間に入ることがあり、
/// そのときオーバーレイをタスクバーの上へ移すとメニューを飛び越えて覆い、メニューが選べなくなる（Issue #20）。
/// UI スレッドで作る。WinEvent のコールバックも UI スレッドのメッセージループで届く。
/// </summary>
internal sealed class TopmostKeeper : IDisposable
{
    private const int CheckIntervalMs = 500;
    private static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly Form _form;
    private readonly Func<bool> _paused;
    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;
    private readonly WinEventProc _proc; // GC に回収されないよう保持する
    private readonly IntPtr _hook;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = CheckIntervalMs };
    private DateTime _lastLog = DateTime.MinValue;
    private int _raisedSinceLog;

    /// <param name="paused">true の間は重なり順を変えない（右クリックメニューを開いている間など）。</param>
    public TopmostKeeper(Form form, Func<bool> paused)
    {
        _form = form;
        _paused = paused;
        _proc = (_, _, _, _, _, _, _) => Check();
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    /// <summary>
    /// above（自分の 1 つ上から順に上へ）の中で、self に重なるタスクバーのうち一番上のものの位置。無ければ -1。
    /// 一番上のタスクバーのすぐ上へ移せば、重なるタスクバーはすべて自分より下になる。
    /// 自分とそのタスクバーの間に、自分に重なる自プロセスの窓（右クリックメニュー・ツールチップなど）があれば -1。
    /// 移すとその窓を飛び越えて覆ってしまうため。その窓が閉じた後の確認で移す。
    /// </summary>
    internal static int FindCoveringTaskbar(IReadOnlyList<ZWindow> above, Rectangle self)
    {
        int found = -1;
        for (int i = 0; i < above.Count; i++)
        {
            if (IsTaskbarClass(above[i].ClassName) && above[i].Bounds.IntersectsWith(self))
            {
                found = i;
            }
        }

        for (int i = 0; i < found; i++)
        {
            if (above[i].Own && above[i].Bounds.IntersectsWith(self))
            {
                return -1;
            }
        }

        return found;
    }

    internal static bool IsTaskbarClass(string className) =>
        className is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    private void Check()
    {
        if (_form.IsDisposed || !_form.IsHandleCreated || !_form.Visible || _paused())
        {
            return;
        }

        IntPtr self = _form.Handle;
        if (!GetWindowRect(self, out var r))
        {
            return;
        }

        var selfRect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        var above = WindowsAbove(self);
        int i = FindCoveringTaskbar(above, selfRect);
        if (i < 0)
        {
            return;
        }

        // タスクバーのすぐ上にある窓の下へ入れる＝タスクバーのすぐ上。タスクバーが一番上なら最前面へ
        IntPtr after = i + 1 < above.Count ? above[i + 1].Handle : HWND_TOPMOST;
        SetWindowPos(self, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        _raisedSinceLog++;
        var now = DateTime.Now;
        if (now - _lastLog >= LogInterval)
        {
            AppLog.Write($"overlay: タスクバーの下に隠れたので前へ戻した（{_raisedSinceLog} 回）");
            _lastLog = now;
            _raisedSinceLog = 0;
        }
    }

    /// <summary>重なり順で self より上にある、表示中のトップレベルウィンドウ（近い順）。</summary>
    private static List<ZWindow> WindowsAbove(IntPtr self)
    {
        var list = new List<ZWindow>();
        var cls = new StringBuilder(256);
        IntPtr h = GetWindow(self, GW_HWNDPREV);
        for (int n = 0; h != IntPtr.Zero && n < 1024; n++, h = GetWindow(h, GW_HWNDPREV))
        {
            if (!IsWindowVisible(h) || !GetWindowRect(h, out var r))
            {
                continue;
            }

            cls.Clear();
            GetClassName(h, cls, cls.Capacity);
            GetWindowThreadProcessId(h, out uint pid);
            list.Add(new ZWindow(h, cls.ToString(), Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), pid == OwnProcessId));
        }

        return list;
    }

    public void Dispose()
    {
        _timer.Dispose();
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
        }
    }

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const uint GW_HWNDPREV = 3;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
