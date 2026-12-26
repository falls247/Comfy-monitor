using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ComfyMonitor;

/// <summary>Win+D だけを検出し、キー入力は Windows にそのまま渡す。</summary>
internal sealed class ShowDesktopShortcut : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x100, WmKeyUp = 0x101, WmSysKeyDown = 0x104, WmSysKeyUp = 0x105;
    private readonly HookProc _proc;
    private readonly IntPtr _hook;
    private readonly Control _dispatch;
    private readonly Action _pressed;
    private readonly DesktopShortcutKeys _keys = new();

    public ShowDesktopShortcut(Control dispatch, Action pressed)
    {
        _dispatch = dispatch;
        _pressed = pressed;
        _ = dispatch.Handle;
        _proc = OnKey;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            AppLog.Write($"Win+D hook failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            int msg = message.ToInt32();
            int key = Marshal.ReadInt32(data);
            bool down = msg is WmKeyDown or WmSysKeyDown;
            bool up = msg is WmKeyUp or WmSysKeyUp;
            if ((down || up) && _keys.Update(key, down,
                IsDown(0x5B) || IsDown(0x5C), IsDown(0x10) || IsDown(0x11) || IsDown(0x12)))
            {
                if (!_dispatch.IsDisposed && _dispatch.IsHandleCreated)
                    _dispatch.BeginInvoke(_pressed);
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    public void Dispose() { if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook); }
    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}

/// <summary>キーリピートを 1 回にまとめ、他の修飾キー付きは対象外にする。</summary>
internal sealed class DesktopShortcutKeys
{
    private bool _dDown;
    public bool Update(int key, bool down, bool win, bool otherModifier)
    {
        if (key != 0x44) return false;
        bool fire = down && !_dDown && win && !otherModifier;
        _dDown = down;
        return fire;
    }
}

/// <summary>一時的な格納の直前に見えていた窓だけを復帰する。</summary>
internal sealed class DesktopVisibility
{
    private (bool Overlay, bool Memo)? _saved;
    public bool Suspended => _saved.HasValue;
    public (bool Overlay, bool Memo) Toggle(bool overlay, bool memo)
    {
        if (_saved is { } saved) { _saved = null; return saved; }
        _saved = (overlay, memo);
        return (false, false);
    }
    public (bool Overlay, bool Memo)? Restore()
    {
        var saved = _saved;
        _saved = null;
        return saved;
    }
}
