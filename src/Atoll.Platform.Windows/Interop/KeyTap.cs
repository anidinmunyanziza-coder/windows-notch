using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Watches for one key pressed and let go on its own, such as a tap of Right
/// Ctrl. A hotkey can't be a lone modifier, so this uses a low-level keyboard
/// hook. The key is never swallowed: Right Ctrl+C still copies, and a tap only
/// counts when no other key was pressed while it was down and it was let go
/// within half a second. Create it on a thread with a message loop (the UI
/// thread); <see cref="Tapped"/> fires there.
/// </summary>
public sealed class KeyTap : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private static readonly TimeSpan MaxHold = TimeSpan.FromMilliseconds(500);

    private readonly int _vk;
    private readonly HookProc _proc; // kept alive while the hook is set
    private IntPtr _hook;
    private bool _down, _spoiled;
    private long _downAt;

    public event Action? Tapped;

    public KeyTap(int virtualKey)
    {
        _vk = virtualKey;
        _proc = OnKey;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
        if (_hook == IntPtr.Zero) throw new InvalidOperationException($"keyboard hook failed ({Marshal.GetLastWin32Error()})");
    }

    private IntPtr OnKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var vk = Marshal.ReadInt32(data);
            var msg = (int)message;
            var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
            if (vk == _vk)
            {
                if (isDown && !_down) { _down = true; _spoiled = false; _downAt = Stopwatch.GetTimestamp(); }
                else if (isUp && _down)
                {
                    _down = false;
                    if (!_spoiled && Stopwatch.GetElapsedTime(_downAt) <= MaxHold) Tapped?.Invoke();
                }
            }
            else if (isDown && _down) _spoiled = true; // a shortcut, not a tap
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
