using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Notices when the keyboard layout of the app in front changes (Win+Space,
/// Alt+Shift), so the notch can show the new one. Windows only tells the app
/// that owns the focus, so this checks the foreground thread's layout four
/// times a second. Switching to another window that uses a different layout
/// doesn't count; only a change inside the same window does.
/// </summary>
public sealed class KeyboardLayoutMonitor
{
    private static KeyboardLayoutMonitor? _shared;
    public static KeyboardLayoutMonitor Shared => _shared ??= new KeyboardLayoutMonitor();

    /// <summary>Raised on the UI thread: short code ("EN") and name ("English (United States)").</summary>
    public event Action<string, string>? Changed;

    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private IntPtr _window;
    private IntPtr _layout;

    private KeyboardLayoutMonitor()
    {
        _poll.Tick += (_, _) => Check();
    }

    public void Start() => _poll.Start();
    public void Stop() => _poll.Stop();

    private void Check()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return;
        var tid = GetWindowThreadProcessId(fg, out _);
        var hkl = GetKeyboardLayout(tid);
        if (hkl == IntPtr.Zero) return; // console hosts and some elevated apps report none

        var sameWindow = fg == _window;
        var changed = hkl != _layout;
        _window = fg;
        _layout = hkl;
        if (!sameWindow || !changed || LayoutCount() < 2) return;
        var (code, name) = Describe(hkl);
        Changed?.Invoke(code, name);
    }

    private static int LayoutCount() => GetKeyboardLayoutList(0, null);

    /// <summary>"EN" and "English (United States)", or the layout's own name
    /// ("United States-Dvorak") when the language has more than one layout.</summary>
    public static (string Code, string Name) Describe(IntPtr hkl)
    {
        var value = (long)hkl;
        var lang = (int)(value & 0xFFFF);
        var device = (int)((value >> 16) & 0xFFFF);
        string code, name;
        try
        {
            var culture = CultureInfo.GetCultureInfo(lang);
            code = culture.TwoLetterISOLanguageName.ToUpperInvariant();
            name = culture.DisplayName;
        }
        catch (CultureNotFoundException)
        {
            code = "??";
            name = $"Layout {lang:X4}";
        }

        if (SameLanguageLayouts(lang) > 1 && LayoutText(KlidFor(lang, device)) is { } text)
            name = text;
        return (code, name);
    }

    /// <summary>The registry id (KLID) of a layout handle's high word.</summary>
    public static string KlidFor(int lang, int device)
    {
        if ((device & 0xF000) == 0xF000)
        {
            // A layout variant: find the KLID whose "Layout Id" matches.
            var layoutId = (device & 0x0FFF).ToString("X4");
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts");
                if (root is not null)
                    foreach (var klid in root.GetSubKeyNames())
                    {
                        using var k = root.OpenSubKey(klid);
                        if (string.Equals(k?.GetValue("Layout Id") as string, layoutId, StringComparison.OrdinalIgnoreCase)
                            && klid.EndsWith(lang.ToString("X4"), StringComparison.OrdinalIgnoreCase))
                            return klid;
                    }
            }
            catch { }
            return $"0000{lang:X4}";
        }
        return $"0000{(device == 0 ? lang : device):X4}";
    }

    private static string? LayoutText(string klid)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\{klid}");
            return k?.GetValue("Layout Text") as string;
        }
        catch { return null; }
    }

    private static int SameLanguageLayouts(int lang)
    {
        var n = GetKeyboardLayoutList(0, null);
        if (n <= 0) return 0;
        var list = new IntPtr[n];
        GetKeyboardLayoutList(n, list);
        var count = 0;
        foreach (var h in list) if (((long)h & 0xFFFF) == lang) count++;
        return count;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int n, IntPtr[]? list);
}
