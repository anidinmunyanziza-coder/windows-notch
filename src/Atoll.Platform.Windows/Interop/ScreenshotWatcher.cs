using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Notices new screenshots: a new image in Pictures\Screenshots (Snipping
/// Tool, Win+PrtSc), or — after PrtSc / Win+Shift+S — a new image on the
/// clipboard that no file followed (Snipping Tool's auto-save turned off).
/// Clipboard-only shots are saved to a temp file so they can be dragged.
/// Raised on the UI thread with the image's path.
/// </summary>
public sealed class ScreenshotWatcher : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly FileSystemWatcher? _folder;
    private readonly DispatcherTimer _poll;
    private uint _clipSeq;
    private DateTime _armedUntil = DateTime.MinValue;
    private DateTime _lastFileAt = DateTime.MinValue;
    private DateTime _clipSeenAt = DateTime.MinValue;
    private string? _lastPath;

    public event Action<string>? Captured;

    public ScreenshotWatcher(Dispatcher ui)
    {
        _ui = ui;
        var dir = ScreenshotsFolder();
        if (dir is not null && Directory.Exists(dir))
        {
            _folder = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.FileName, IncludeSubdirectories = false };
            _folder.Created += (_, e) => OnFile(e.FullPath);
            _folder.Renamed += (_, e) => OnFile(e.FullPath);
            _folder.EnableRaisingEvents = true;
        }

        _ = CapsLockMonitor.Shared; // the keyboard sink feeds KeyPressed
        CapsLockMonitor.KeyPressed += OnKey;
        _poll = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(300) };
        _poll.Tick += (_, _) => PollClipboard();
    }

    public void Dispose()
    {
        CapsLockMonitor.KeyPressed -= OnKey;
        _folder?.Dispose();
        _poll.Stop();
    }

    private static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    private void OnFile(string path)
    {
        if (!IsImage(path)) return;
        _ui.BeginInvoke(async () =>
        {
            // Wait for the writer to finish.
            for (var i = 0; i < 20 && !Readable(path); i++) await System.Threading.Tasks.Task.Delay(150);
            if (!Readable(path) || path == _lastPath) return;
            _lastFileAt = DateTime.UtcNow;
            Raise(path);
        });
    }

    private static bool Readable(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return f.Length > 0;
        }
        catch { return false; }
    }

    private void OnKey(ushort vkey)
    {
        var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
        var win = (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;
        if (vkey != 0x2C && !(vkey == 0x53 && shift && win)) return; // PrtSc, Win+Shift+S
        _ui.BeginInvoke(() =>
        {
            _clipSeq = GetClipboardSequenceNumber();
            _clipSeenAt = DateTime.MinValue;
            _armedUntil = DateTime.UtcNow.AddSeconds(45); // time to pick the area
            _poll.Start();
        });
    }

    private void PollClipboard()
    {
        var now = DateTime.UtcNow;
        if (now > _armedUntil) { _poll.Stop(); return; }

        if (_clipSeenAt == DateTime.MinValue)
        {
            var seq = GetClipboardSequenceNumber();
            if (seq == _clipSeq) return;
            _clipSeq = seq;
            bool image;
            try { image = Clipboard.ContainsImage(); } catch { return; }
            if (!image) return;
            _clipSeenAt = now;
            return;
        }

        // Give Snipping Tool a moment to save the file itself.
        if (now - _clipSeenAt < TimeSpan.FromSeconds(1.5)) return;
        _poll.Stop();
        if (_lastFileAt > _clipSeenAt.AddSeconds(-2)) return;
        try
        {
            if (Clipboard.GetImage() is not { } img) return;
            var dir = Path.Combine(Path.GetTempPath(), "Atoll Screenshots");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
            using (var f = File.Create(path))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(img));
                enc.Save(f);
            }
            Raise(path);
        }
        catch { /* clipboard busy */ }
    }

    private void Raise(string path)
    {
        _lastPath = path;
        Captured?.Invoke(path);
    }

    /// <summary>The Screenshots known folder (usually Pictures\Screenshots).</summary>
    public static string? ScreenshotsFolder()
    {
        var id = new Guid("b7bede81-df94-4682-a7d8-57a52620b86f");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
        {
            var s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return s;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
