using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atoll.Platform.Windows.Interop;

public enum ShortcutKind { App, Website, File, Folder, System }

/// <summary>One dock tile. <see cref="Target"/> is an AppsFolder id (App), an
/// http(s) URL (Website), a path (File/Folder) or a <see cref="SystemShortcuts"/>
/// key (System).</summary>
public sealed record DockShortcut(string Id, ShortcutKind Kind, string Name, string Target)
{
    public static DockShortcut Create(ShortcutKind kind, string name, string target) =>
        new(Guid.NewGuid().ToString("N")[..12], kind, name, target);
}

/// <summary>Built-in actions offered on the System tab.</summary>
public static class SystemShortcuts
{
    public sealed record Item(string Key, string Name, string? IconSource);

    private static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static readonly IReadOnlyList<Item> All = new[]
    {
        new Item("taskmgr", "Task Manager", Path.Combine(Win, "System32", "Taskmgr.exe")),
        new Item("settings", "Settings", @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"),
        new Item("explorer", "File Explorer", Path.Combine(Win, "explorer.exe")),
        new Item("control", "Control Panel", Path.Combine(Win, "System32", "control.exe")),
        new Item("snip", "Screen snip", @"shell:AppsFolder\Microsoft.ScreenSketch_8wekyb3d8bbwe!App"),
        new Item("lock", "Lock screen", null),
        new Item("recycle", "Empty Recycle Bin", "::{645FF040-5081-101B-9F08-00AA002F954E}"),
    };

    public static Item? Find(string key) => All.FirstOrDefault(i => i.Key == key);
}

/// <summary>Saved shortcuts in %LOCALAPPDATA%\Atoll\shortcuts.json; their icons
/// are cached as PNGs beside it so the dock works offline.</summary>
/// <summary>Unread counts for dock tiles: notifications in the notification
/// centre from the app a tile opens.</summary>
public static class DockBadges
{
    public static int Count(DockShortcut s, IEnumerable<(string App, string? AppId)> senders)
    {
        if (s.Kind != ShortcutKind.App) return 0;
        return senders.Count(n =>
            string.Equals(n.AppId, s.Target, StringComparison.OrdinalIgnoreCase)
            || string.Equals(n.App, s.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"1"…"99", then "99+".</summary>
    public static string Label(int count) => count > 99 ? "99+" : count.ToString();
}

public sealed class ShortcutStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _file;
    public string IconFolder { get; }
    public List<DockShortcut> Items { get; private set; } = new();

    public event Action? Changed;

    public ShortcutStore(string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Atoll");
        _file = Path.Combine(folder, "shortcuts.json");
        IconFolder = Path.Combine(folder, "ShortcutIcons");
    }

    public string IconPath(DockShortcut s) => Path.Combine(IconFolder, s.Id + ".png");

    public void Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                Items = JsonSerializer.Deserialize<List<DockShortcut>>(File.ReadAllText(_file), Json) ?? new();
                return;
            }
        }
        catch { /* unreadable: start over below, keep the bad file out of the way */ }

        Items = new List<DockShortcut>
        {
            DockShortcut.Create(ShortcutKind.System, "Task Manager", "taskmgr"),
            DockShortcut.Create(ShortcutKind.System, "File Explorer", "explorer"),
            DockShortcut.Create(ShortcutKind.Folder, "Downloads", DownloadsFolder()),
        };
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Items, Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* disk full / locked: keep the in-memory list */ }
        Changed?.Invoke();
    }

    public void Add(DockShortcut s) { Items.Add(s); Save(); }

    public void Remove(DockShortcut s)
    {
        Items.RemoveAll(i => i.Id == s.Id);
        try { File.Delete(IconPath(s)); } catch { /* in use */ }
        Save();
    }

    public void Move(DockShortcut s, int index)
    {
        var from = Items.FindIndex(i => i.Id == s.Id);
        if (from < 0) return;
        Items.RemoveAt(from);
        Items.Insert(Math.Clamp(index, 0, Items.Count), s);
        Save();
    }

    public static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0)
            {
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch { /* fall back */ }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

public static class ShortcutLauncher
{
    /// <summary>"youtube.com" → "https://youtube.com/"; null unless http(s).</summary>
    public static Uri? NormalizeUrl(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t) || t.Contains(' ')) return null;
        if (!t.Contains("://")) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (!u.Host.Contains('.') && u.Host != "localhost") return null;
        return u;
    }

    /// <summary>"www.youtube.com" → "Youtube".</summary>
    public static string NameFromUrl(Uri u)
    {
        var host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        var first = host.Split('.')[0];
        return first.Length == 0 ? host : char.ToUpperInvariant(first[0]) + first[1..];
    }

    /// <summary>Opens a shortcut; returns an error to show, or null.</summary>
    public static string? Launch(DockShortcut s, IntPtr owner = default)
    {
        try
        {
            switch (s.Kind)
            {
                case ShortcutKind.App:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{s.Target}") { UseShellExecute = true });
                    return null;
                case ShortcutKind.Website:
                    if (NormalizeUrl(s.Target) is not { } url) return "That address isn't a website";
                    Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                    return null;
                case ShortcutKind.File:
                    if (!File.Exists(s.Target)) return $"{s.Name} was moved or deleted";
                    Process.Start(new ProcessStartInfo(s.Target) { UseShellExecute = true });
                    return null;
                case ShortcutKind.Folder:
                    if (!Directory.Exists(s.Target)) return $"{s.Name} was moved or deleted";
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{s.Target}\"") { UseShellExecute = true });
                    return null;
                case ShortcutKind.System:
                    return RunSystem(s.Target, owner);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
        {
            return null; // the user said no to the UAC prompt
        }
        catch (Exception ex)
        {
            return $"Couldn't open {s.Name}: {ex.Message}";
        }
        return null;
    }

    private static string? RunSystem(string key, IntPtr owner)
    {
        switch (key)
        {
            case "taskmgr": Shell("taskmgr.exe"); break;
            case "settings": Shell("ms-settings:"); break;
            case "explorer": Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); break;
            case "control": Shell("control.exe"); break;
            case "snip": Shell("ms-screenclip:"); break;
            case "lock": LockWorkStation(); break;
            // Windows asks "are you sure?" itself (no SHERB_NOCONFIRMATION).
            case "recycle":
                // Can take many seconds; Windows still asks before deleting.
                var t = new System.Threading.Thread(() => SHEmptyRecycleBin(owner, null, 0)) { IsBackground = true };
                t.SetApartmentState(System.Threading.ApartmentState.STA);
                t.Start();
                break;
            default: return "Unknown system shortcut";
        }
        return null;
    }

    private static void Shell(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
}
