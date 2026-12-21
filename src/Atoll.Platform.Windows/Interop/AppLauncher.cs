using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// "open spotify" / "close chrome" for the assistant. Apps come from the
/// shell's Apps folder (Start menu shortcuts and Store apps alike); closing
/// asks the program's windows to close, like clicking ✕, and only ends it if
/// it lingers with no window (tray apps).
/// Names are matched loosely so typos and partial names still work.
/// </summary>
public static class AppLauncher
{
    private static readonly Regex Command = new(
        @"^\s*(?:please\s+)?(?<verb>open|launch|start|run|close|quit|exit|kill)\s+(?:the\s+)?(?<name>.+?)(?:\s+app)?\s*[.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Shell processes never closed: a close sent to Explorer's
    /// desktop window opens the Shut Down dialog, and the frame host owns every
    /// Store app window.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ApplicationFrameHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "TextInputHost", "LockApp", "dwm", "csrss", "winlogon", "SystemSettingsBroker",
        "svchost", "sihost", "RuntimeBroker", "conhost", "ctfmon", "taskhostw", "fontdrvhost", "dllhost",
        "SecurityHealthSystray", "MsMpEng", "audiodg", "smss", "wininit", "services", "lsass", "System", "Idle",
        "Registry", "WidgetService", "Widgets", "PhoneExperienceHost",
    };

    private static readonly string[] Noise = { "uninstall", "readme", "help", "website", "documentation", "release notes", "license" };

    private static List<(string Name, string Id)>? _apps;
    private static DateTime _appsAt;

    /// <summary>True when the text looks like an open/close command.</summary>
    public static bool IsCommand(string text) => Command.IsMatch(text);

    /// <summary>Runs an open/close command. Returns a message for the user, or
    /// null when the text isn't a command or nothing matched (so it can go to
    /// the AI instead).</summary>
    public static async Task<string?> TryRunAsync(string text)
    {
        var m = Command.Match(text);
        if (!m.Success) return null;
        var name = m.Groups["name"].Value.Trim();
        var verb = m.Groups["verb"].Value.ToLowerInvariant();
        if (verb is "open" or "launch" or "start" or "run") return Open(name);
        return await CloseAsync(name, force: verb == "kill");
    }

    private static string? Open(string query) =>
        Best(Apps(), a => a.Name, query) is { } app ? Launch(app).Message : null;

    private static (bool Ok, string Message) Launch((string Name, string Id) app)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Id}") { UseShellExecute = true });
            return (true, $"Opening {app.Name}…");
        }
        catch (Exception ex) { return (false, $"Couldn't open {app.Name}: {ex.Message}"); }
    }

    /// <summary>
    /// The app pill: opens the app named, or closes it when it's already
    /// running. "open x" / "close x" still force one or the other. Ok is false
    /// when nothing matched or the app couldn't start.
    /// </summary>
    public static async Task<(bool Ok, string Message)> ToggleAsync(string query)
    {
        query = query.Trim();
        if (query.Length == 0) return (false, "");
        if (IsCommand(query))
            return await TryRunAsync(query) is { } said ? (!said.StartsWith("Couldn't"), said) : (false, $"No app called \"{query}\"");

        if (Best(Apps(), a => a.Name, query) is not { } app)
        {
            // Not in the Start menu: maybe a running program by that name.
            var closed = await CloseAsync(query, force: false);
            return closed is null ? (false, $"No app called \"{query}\"") : (true, closed);
        }

        var windows = TopWindows();
        var programs = Programs(windows);
        var exe = AppTarget(app.Id);
        // Running? Same exe as the Start-menu entry, else a windowed program
        // with the app's name (launchers like Discord's Update.exe).
        Program? running = null;
        if (exe is not null)
            foreach (var p in programs)
                if (p.Paths.Contains(exe, StringComparer.OrdinalIgnoreCase)) { running = p; break; }
        running ??= Best(programs.Where(p => p.Windows.Count > 0), p => p.Label, app.Name, minScore: 0.85);
        if (running is { } prog) return (true, await CloseProgramAsync(prog, force: false));

        // Store apps: their window belongs to the frame host, titled with the app's name.
        if (exe is null && Best(windows.Where(w => w.Class == "ApplicationFrameWindow"), w => w.Title, app.Name, minScore: 0.9) is { } win)
        {
            PostMessage(win.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return (true, $"Closing {win.Title}.");
        }
        return Launch(app);
    }

    /// <summary>
    /// Closes a program: every top-level window of it gets WM_CLOSE (like ✕).
    /// If it is still running 2 s later with no visible window — it hid to the
    /// tray, or never had a window — it is ended. A window still showing (a
    /// "save changes?" prompt) is left for the user. "kill" skips the wait.
    /// </summary>
    private static async Task<string?> CloseAsync(string query, bool force)
    {
        var windows = TopWindows();
        var programs = Programs(windows);

        // Windowed programs first, then a window title, then a windowless
        // program (it gets ended, so it needs a closer match).
        var hit = Best(programs.Where(p => p.Windows.Count > 0), p => p.Label, query);
        if (hit is null && CloseByTitle(windows, query) is { } byTitle) return byTitle;
        hit ??= Best(programs.Where(p => p.Windows.Count == 0), p => p.Label, query, minScore: 0.85);
        if (hit is not { } prog) return null;
        return await CloseProgramAsync(prog, force);
    }

    private readonly record struct Program(string Label, List<Process> Procs, List<TopWindow> Windows, List<string> Paths);

    /// <summary>Running programs in this session, grouped by process name.</summary>
    private static List<Program> Programs(List<TopWindow> windows)
    {
        var self = Environment.ProcessId;
        var session = Process.GetCurrentProcess().SessionId;
        return Process.GetProcesses()
            .Where(p => p.Id != self && Session(p) == session && !Protected.Contains(p.ProcessName))
            .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var procs = g.ToList();
                var pids = procs.Select(p => p.Id).ToHashSet();
                return new Program(Describe(procs), procs, windows.Where(w => pids.Contains(w.Pid)).ToList(),
                    procs.Select(p => ImagePath(p.Id)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            })
            .ToList();
    }

    private static async Task<string> CloseProgramAsync(Program prog, bool force)
    {
        foreach (var w in prog.Windows) PostMessage(w.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        if (!force)
            for (var i = 0; i < 10 && prog.Procs.Any(Alive); i++) await Task.Delay(200);

        var alive = prog.Procs.Where(Alive).ToList();
        if (alive.Count == 0) return $"Closed {prog.Label}.";
        var pidsLeft = alive.Select(p => p.Id).ToHashSet();
        if (!force && TopWindows().Any(w => pidsLeft.Contains(w.Pid)))
            return $"{prog.Label} is asking something before it closes.";

        foreach (var p in alive)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone or access denied */ }
        }
        return $"Quit {prog.Label}.";
    }

    /// <summary>Last resort: a window whose title matches — Store apps whose
    /// windows belong to the frame host (Settings …) and Explorer folders.</summary>
    private static string? CloseByTitle(List<TopWindow> windows, string query)
    {
        var self = Environment.ProcessId;
        var candidates = windows.Where(w => w.Pid != self && (w.Class is "ApplicationFrameWindow" or "CabinetWClass"
            || !Protected.Contains(ProcessName(w.Pid))));
        if (Best(candidates, w => w.Title, query, minScore: 0.8) is not { } win) return null;
        PostMessage(win.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        return $"Closing {win.Title}.";
    }

    private static string? ImagePath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static bool Alive(Process p)
    {
        try { return !p.HasExited; } catch { return false; }
    }

    private static int Session(Process p)
    {
        try { return p.SessionId; } catch { return -1; }
    }

    private static string ProcessName(int pid)
    {
        try { return Process.GetProcessById(pid).ProcessName; } catch { return ""; }
    }

    // ── top-level windows ─────────────────────────────────────────────────

    private readonly record struct TopWindow(IntPtr Handle, int Pid, string Title, string Class);

    private const uint WM_CLOSE = 0x0010;
    private const uint GW_OWNER = 4;
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);

    /// <summary>Visible, unowned, titled top-level windows (what the taskbar shows).</summary>
    private static List<TopWindow> TopWindows()
    {
        var list = new List<TopWindow>();
        var sb = new StringBuilder(256);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            sb.Clear();
            if (GetWindowText(h, sb, sb.Capacity) == 0) return true;
            var title = sb.ToString();
            sb.Clear();
            GetClassName(h, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            GetWindowThreadProcessId(h, out var pid);
            list.Add(new TopWindow(h, pid, title, cls));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Friendly name: file description ("Google Chrome") when readable,
    /// else the process name.</summary>
    private static string Describe(List<Process> procs)
    {
        foreach (var p in procs.Take(3))
        {
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
            }
            catch { /* elevated or 32/64-bit mismatch */ }
        }
        return procs[0].ProcessName;
    }

    /// <summary>Installed apps, cached for a minute.</summary>
    /// <summary>The exe a desktop app's Start-menu entry points at, when it
    /// has one (its icon is better than the entry's for some apps).</summary>
    public static string? AppTarget(string appId)
    {
        // One scan of the Start menu, then lookups (the sheet asks per row).
        if (_targets is null || DateTime.UtcNow - _targetsAt > TimeSpan.FromMinutes(2))
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                foreach (var item in shell.NameSpace("shell:AppsFolder").Items())
                {
                    string? target = item.ExtendedProperty("System.Link.TargetParsingPath") as string;
                    if (!string.IsNullOrEmpty(target)) map[(string)item.Path] = target;
                }
            }
            catch { /* shell unavailable */ }
            _targets = map;
            _targetsAt = DateTime.UtcNow;
        }
        return _targets.TryGetValue(appId, out var t) && System.IO.File.Exists(t) ? t : null;
    }

    private static Dictionary<string, string>? _targets;
    private static DateTime _targetsAt;

    /// <summary>Start-menu apps by name (helpers like "Uninstall X" left out).</summary>
    public static List<(string Name, string Id)> InstalledApps() =>
        Apps().Where(a => !Noise.Any(n => a.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(a => a.Id).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static List<(string Name, string Id)> Apps()
    {
        if (_apps is not null && DateTime.UtcNow - _appsAt < TimeSpan.FromMinutes(1)) return _apps;
        var list = new List<(string, string)>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (var item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string name = item.Name;
                string id = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(id)) list.Add((name, id));
            }
        }
        catch { /* shell unavailable */ }
        _appsAt = DateTime.UtcNow;
        return _apps = list;
    }

    // ── fuzzy matching ─────────────────────────────────────────────────────

    public static T? Best<T>(IEnumerable<T> items, Func<T, string> label, string query, double minScore = 0.62) where T : struct
    {
        var q = Norm(query);
        if (q.Length == 0) return null;
        var wantsNoise = Noise.Any(n => q.Contains(Norm(n)));
        T? best = null;
        double bestScore = 0;
        foreach (var item in items)
        {
            var l = label(item);
            if (!wantsNoise && Noise.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
            var s = Score(q, l);
            if (s > bestScore) { bestScore = s; best = item; }
        }
        return bestScore >= minScore ? best : null;
    }

    /// <summary>1 = exact; prefix and whole-word hits score high; otherwise the
    /// best edit-distance similarity against the full name or any word.</summary>
    public static double Score(string q, string label)
    {
        var n = Norm(label);
        if (n.Length == 0) return 0;
        if (n == q) return 1;
        var words = Regex.Split(label.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0).ToArray();
        if (words.Contains(q)) return 0.95 - Math.Min(0.1, words.Length * 0.01);
        if (n.StartsWith(q) && q.Length >= 3) return 0.9 - Math.Min(0.1, (n.Length - q.Length) * 0.005);
        if (q.Length >= 4 && n.Contains(q)) return 0.8;
        var sim = Similarity(q, n);
        foreach (var w in words) sim = Math.Max(sim, Similarity(q, w) - 0.03);
        return sim;
    }

    private static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]", "");

    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0];
            d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return 1 - d[b.Length] / (double)Math.Max(a.Length, b.Length);
    }
}
