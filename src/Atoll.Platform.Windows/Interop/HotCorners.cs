using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Atoll.Platform.Windows.Interop;

public enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// Hot corners: push the pointer into a screen corner and hold it there a
/// moment to run an action. Only real corners count (not where two monitors
/// meet), never while a mouse button is held, and never over a fullscreen app.
/// </summary>
public sealed class HotCorners : IDisposable
{
    private const int Dwell = 250;   // ms in the corner before it fires
    private const int Size = 3;      // px from the very corner that count
    private const int Rearm = 40;    // px to move out before it can fire again

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Func<Corner, string> _actionFor;
    private readonly Action<Corner, string> _run;
    private Corner? _in;
    private DateTime _since;
    private bool _fired;
    private POINT _firedAt;

    /// <param name="actionFor">The action id set for a corner ("none" = off).</param>
    /// <param name="run">Runs an action on the UI thread.</param>
    public HotCorners(Func<Corner, string> actionFor, Action<Corner, string> run)
    {
        _actionFor = actionFor;
        _run = run;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    private void Tick()
    {
        if (!GetCursorPos(out var p)) return;

        if (_fired)
        {
            if (Math.Abs(p.X - _firedAt.X) > Rearm || Math.Abs(p.Y - _firedAt.Y) > Rearm) _fired = false;
            return;
        }

        var corner = CornerAt(p);
        if (corner is null || (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0)
        {
            _in = null;
            return;
        }
        if (_in != corner) { _in = corner; _since = DateTime.UtcNow; return; }
        if ((DateTime.UtcNow - _since).TotalMilliseconds < Dwell) return;

        _in = null;
        _fired = true;
        _firedAt = p;
        var action = _actionFor(corner.Value);
        if (action == "none" || IsFullscreenUnder(p)) return;
        _run(corner.Value, action);
    }

    /// <summary>The corner the point is in, if that corner is a real outer
    /// edge of the desktop on both sides.</summary>
    private static Corner? CornerAt(POINT p)
    {
        var mon = MonitorFromPoint(p, 0);
        if (mon == IntPtr.Zero) return null;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref info)) return null;
        var r = info.rcMonitor;
        bool left = p.X <= r.Left + Size - 1, right = p.X >= r.Right - Size;
        bool top = p.Y <= r.Top + Size - 1, bottom = p.Y >= r.Bottom - Size;
        if (!(left || right) || !(top || bottom)) return null;

        // Another monitor just past either edge → not a corner you can "hit".
        int ox = left ? r.Left - 2 : r.Right + 1, oy = top ? r.Top - 2 : r.Bottom + 1;
        if (MonitorFromPoint(new POINT { X = ox, Y = p.Y }, 0) != IntPtr.Zero) return null;
        if (MonitorFromPoint(new POINT { X = p.X, Y = oy }, 0) != IntPtr.Zero) return null;

        return (top, left) switch
        {
            (true, true) => Corner.TopLeft,
            (true, false) => Corner.TopRight,
            (false, true) => Corner.BottomLeft,
            _ => Corner.BottomRight,
        };
    }

    /// <summary>True when the window under the pointer covers its whole monitor
    /// (a game or video) — corners stay quiet there.</summary>
    private static bool IsFullscreenUnder(POINT p)
    {
        var w = GetAncestor(WindowFromPoint(p), 2);
        if (w == IntPtr.Zero || w == GetShellWindow() || w == GetDesktopWindow()) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(w, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        if (!GetWindowRect(w, out var wr)) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromPoint(p, 2), ref info)) return false;
        var m = info.rcMonitor;
        return wr.Left <= m.Left && wr.Top <= m.Top && wr.Right >= m.Right && wr.Bottom >= m.Bottom;
    }

    // ------------------------------------------------------------------
    // Actions
    // ------------------------------------------------------------------

    /// <summary>Runs one of the built-in actions; false if the id isn't one.</summary>
    public static bool RunBuiltIn(string action)
    {
        switch (action)
        {
            case "taskview": Keys(0x5B, 0x09); return true;           // Win+Tab
            case "desktop": Keys(0x5B, 0x44); return true;            // Win+D
            case "notifications": Keys(0x5B, 0x4E); return true;      // Win+N
            case "start": Keys(0x5B); return true;                    // Win
            case "lock": LockWorkStation(); return true;
            case "screenoff": PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2)); return true;
            case "screensaver": StartScreenSaver(); return true;
            default: return false;
        }
    }

    /// <summary>Starts the screen saver set in Windows; with none set (the
    /// default), Windows' blank one, so the corner always does something.</summary>
    private static void StartScreenSaver()
    {
        var scr = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "SCRNSAVE.EXE", null) as string;
        if (string.IsNullOrWhiteSpace(scr) || !System.IO.File.Exists(scr))
            scr = System.IO.Path.Combine(Environment.SystemDirectory, "scrnsave.scr");
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(scr, "/s") { UseShellExecute = false }); }
        catch { PostMessage(GetDesktopWindow(), 0x0112, new IntPtr(0xF140), IntPtr.Zero); }
    }

    /// <summary>Label shown when a corner fires.</summary>
    public static string Label(string action) => action switch
    {
        "taskview" => "Task view",
        "desktop" => "Show desktop",
        "notifications" => "Notifications",
        "start" => "Start",
        "lock" => "Lock",
        "screenoff" => "Screen off",
        "screensaver" => "Screen saver",
        "livetext" => "Live Text",
        "controlcenter" => "Control Center",
        "launchpad" => "Launchpad",
        "record" => ScreenRecorder.Shared.IsRecording ? "Stop recording" : "Record screen",
        _ => action,
    };

    /// <summary>Presses the keys down in order, then lets go in reverse.</summary>
    private static void Keys(params byte[] vk)
    {
        foreach (var k in vk) keybd_event(k, 0, k == 0x5B ? 0x1u : 0u, UIntPtr.Zero);
        for (var i = vk.Length - 1; i >= 0; i--) keybd_event(vk[i], 0, (vk[i] == 0x5B ? 0x1u : 0u) | 0x2, UIntPtr.Zero);
    }

    public void Dispose() => _timer.Stop();

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
