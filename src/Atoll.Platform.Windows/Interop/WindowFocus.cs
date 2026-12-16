using System;
using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Brings one of our windows to the front with keyboard focus. Windows only
/// lets the app the user is working in take focus; a hotkey counts, but a hot
/// corner (a timer seeing the pointer) doesn't, so a plain Activate() leaves
/// e.g. Live Text without focus and Esc goes to the other app. Joining the
/// foreground window's input queue for a moment lifts that block.
/// </summary>
public static class WindowFocus
{
    public static void Take(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var fg = GetForegroundWindow();
        if (fg == hwnd) return;
        var fgThread = GetWindowThreadProcessId(fg, out _);
        var ours = GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != ours && AttachThreadInput(ours, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            SetFocus(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(ours, fgThread, false);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr h);
}
