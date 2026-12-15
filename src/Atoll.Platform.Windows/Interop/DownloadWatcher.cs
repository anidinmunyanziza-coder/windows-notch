using System.IO;
using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Raises <see cref="Completed"/> when a browser finishes a download in the
/// user's Downloads folder. Browsers write to a temp name (.crdownload, .part …)
/// and rename it to the real name when done, so a rename away from a temp
/// extension is a finished download. While temp files are growing,
/// <see cref="Progress"/> reports their total size each second (null once none
/// are active). Events arrive on a thread-pool thread.
/// </summary>
public sealed class DownloadWatcher
{
    private static readonly string[] TempExtensions = { ".crdownload", ".part", ".partial", ".download", ".tmp" };
    private static DownloadWatcher? _shared;
    public static DownloadWatcher Shared => _shared ??= new DownloadWatcher();

    public event Action<string>? Completed;
    public event Action<long?>? Progress;

    private readonly FileSystemWatcher? _watcher;
    private readonly string? _dir;
    private readonly Timer _poll;
    private bool _polling;
    /// <summary>Last seen size of each temp file and when it last grew.</summary>
    private readonly Dictionary<string, (long Size, DateTime Grew)> _seen = new();
    private string _lastPath = "";
    private DateTime _lastAt;

    private DownloadWatcher()
    {
        _poll = new Timer(_ => Poll());
        var dir = _dir = DownloadsFolder();
        if (dir is null || !Directory.Exists(dir)) return;
        _watcher = new FileSystemWatcher(dir) { IncludeSubdirectories = false };
        _watcher.Renamed += OnRenamed;
        _watcher.Created += (_, e) => { if (IsTemp(e.FullPath)) StartPolling(); };
        _watcher.Changed += (_, e) => { if (IsTemp(e.FullPath)) StartPolling(); };
        _watcher.EnableRaisingEvents = true;
    }

    private void StartPolling()
    {
        lock (TempExtensions)
        {
            if (_polling) return;
            _polling = true;
            _poll.Change(0, 1000);
        }
    }

    /// <summary>Sums temp files that grew in the last 15 s (others are paused
    /// or abandoned). Sizes come from a fresh per-file query: directory
    /// listings report a stale size while the browser holds the file open.</summary>
    private void Poll()
    {
        long total = 0;
        var any = false;
        var now = DateTime.UtcNow;
        try
        {
            var live = new HashSet<string>();
            foreach (var path in Directory.EnumerateFiles(_dir!))
            {
                if (!IsTemp(path)) continue;
                live.Add(path);
                var size = new FileInfo(path).Length;
                var grew = _seen.TryGetValue(path, out var prev) && prev.Size == size ? prev.Grew : now;
                _seen[path] = (size, grew);
                if (now - grew > TimeSpan.FromSeconds(15)) continue;
                total += size;
                any = true;
            }
            foreach (var gone in _seen.Keys.Where(k => !live.Contains(k)).ToList()) _seen.Remove(gone);
        }
        catch { /* folder busy or file just renamed: try next tick */ return; }

        if (!any)
        {
            lock (TempExtensions)
            {
                _polling = false;
                _poll.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        Progress?.Invoke(any ? total : null);
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (IsTemp(e.FullPath)) StartPolling();
        if (!IsTemp(e.OldFullPath) || IsTemp(e.FullPath)) return;
        lock (TempExtensions)
        {
            if (e.FullPath == _lastPath && DateTime.UtcNow - _lastAt < TimeSpan.FromSeconds(3)) return;
            _lastPath = e.FullPath;
            _lastAt = DateTime.UtcNow;
        }
        Completed?.Invoke(e.FullPath);
    }

    private static bool IsTemp(string path)
    {
        var ext = Path.GetExtension(path);
        return TempExtensions.Any(t => string.Equals(t, ext, StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags,
        IntPtr token, out IntPtr path);

    private static string? DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B"); // FOLDERID_Downloads
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }
}
