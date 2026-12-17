using System;
using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Watches for a Windows update that is waiting for a restart, so the notch
/// can warn before Windows restarts on its own. Reads the same registry flags
/// Windows Update sets (no admin needed) every 10 minutes. Can schedule the
/// restart for tonight with <c>shutdown /r /t</c>, which apps still get to
/// block if they have unsaved work, and cancel it with <c>shutdown /a</c>.
/// </summary>
public sealed class RestartWatcher
{
    private static RestartWatcher? _shared;
    public static RestartWatcher Shared => _shared ??= new RestartWatcher();

    /// <summary>Raised on the UI thread when a restart becomes needed, and
    /// again every <see cref="RemindEvery"/> while it still is.</summary>
    public event Action? Needed;

    public static readonly TimeSpan RemindEvery = TimeSpan.FromHours(4);

    /// <summary>When Atoll scheduled the restart for; null when it didn't.</summary>
    public DateTime? ScheduledFor { get; private set; }

    public bool IsPending { get; private set; }

    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMinutes(10) };
    private DateTime _lastWarned = DateTime.MinValue;

    private RestartWatcher()
    {
        _poll.Tick += (_, _) => Check();
    }

    /// <summary>Starts watching; the first check runs after <paramref name="firstCheck"/>.</summary>
    public void Start(TimeSpan firstCheck)
    {
        var first = new DispatcherTimer { Interval = firstCheck };
        first.Tick += (_, _) => { first.Stop(); Check(); _poll.Start(); };
        first.Start();
    }

    public void Stop() => _poll.Stop();

    private void Check()
    {
        IsPending = ReadPending();
        if (!IsPending) { _lastWarned = DateTime.MinValue; ScheduledFor = null; return; }
        if (ScheduledFor is not null) return; // the user already picked a time
        if (DateTime.UtcNow - _lastWarned < RemindEvery) return;
        _lastWarned = DateTime.UtcNow;
        Needed?.Invoke();
    }

    private static bool ReadPending()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("ATOLL_FAKE_RESTART") == "1") return true;
#endif
        return KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")
            || KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
    }

    private static bool KeyExists(string path)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(path); return k is not null; }
        catch { return false; }
    }

    /// <summary>The next 3:00 AM after <paramref name="now"/>.</summary>
    public static DateTime NextNight(DateTime now)
    {
        var t = now.Date.AddHours(3);
        return t > now.AddMinutes(30) ? t : t.AddDays(1);
    }

    /// <summary>Schedules a restart for 3:00 AM.</summary>
    public bool ScheduleTonight()
    {
        var at = NextNight(DateTime.Now);
        var seconds = (int)Math.Ceiling((at - DateTime.Now).TotalSeconds);
        if (!Run($"/r /t {seconds} /d p:2:17 /c \"Restarting to finish Windows updates (set from Atoll).\"")) return false;
        ScheduledFor = at;
        return true;
    }

    public bool Cancel()
    {
        var ok = Run("/a");
        if (ok) ScheduledFor = null;
        return ok;
    }

    /// <summary>Restarts now; apps with unsaved work can still stop it.</summary>
    public bool RestartNow() => Run("/r /t 0 /d p:2:17");

    public static void OpenSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); }
        catch { }
    }

    private static bool Run(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("shutdown.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true,
            });
            p?.WaitForExit(5000);
            return p is { HasExited: true, ExitCode: 0 };
        }
        catch { return false; }
    }
}
