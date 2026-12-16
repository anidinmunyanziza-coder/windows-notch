using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Feeds <see cref="GlassPanel"/>s in one window with a copy of the screen
/// behind that window. The window leaves itself out of screen capture so it
/// can sample what is underneath (which also keeps it out of screenshots and
/// screen shares). Used by the shortcut dock and the HUD windows.
/// </summary>
public sealed class GlassBackdrop : IDisposable
{
    private const int CapturePadPx = 40;

    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly Func<IEnumerable<GlassPanel>> _panels;
    private IntPtr _hwnd;
    private Timer? _timer;
    private int _busy;
    private int _intervalMs = 1000;

    public bool Enabled { get; }

    public GlassBackdrop(Window window, FrameworkElement root, bool glass, Func<IEnumerable<GlassPanel>> panels)
    {
        _window = window;
        _root = root;
        _panels = panels;
        Enabled = glass && TransparencyEnabled();
        if (window is { } w) w.SourceInitialized += (_, _) => Attach();
    }

    /// <summary>Refresh interval: fast while something moves or is open, slow
    /// while idle; <see cref="Timeout.Infinite"/> stops it.</summary>
    public int IntervalMs
    {
        get => _intervalMs;
        set
        {
            if (value == _intervalMs) return;
            _intervalMs = value;
            _timer?.Change(value == Timeout.Infinite ? Timeout.Infinite : 0, value);
        }
    }

    /// <summary>Takes a new sample now.</summary>
    public void Refresh() => _timer?.Change(0, _intervalMs);

    private void Attach()
    {
        _hwnd = new WindowInteropHelper(_window).Handle;
        if (!Enabled) return;
        SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        _timer = new Timer(_ => Tick(), null, 150, _intervalMs);
    }

    public void Dispose() => _timer?.Dispose();

    public static bool TransparencyEnabled()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("EnableTransparency") is not int v || v != 0;
        }
        catch { return true; }
    }

    private void Tick()
    {
        if (_hwnd == IntPtr.Zero || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (!IsWindowVisible(_hwnd) || !GetWindowRect(_hwnd, out var r)) return;
            int x = r.Left - CapturePadPx, y = r.Top - CapturePadPx;
            int w = r.Right - r.Left + 2 * CapturePadPx, h = r.Bottom - r.Top + 2 * CapturePadPx;
            if (w <= 2 * CapturePadPx || h <= 2 * CapturePadPx) return;
            var img = Grab(x, y, w, h);
            if (img is null) return;
            _window.Dispatcher.BeginInvoke(() => Apply(img), DispatcherPriority.Render);
        }
        catch { /* a missed frame */ }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private void Apply(BitmapSource img)
    {
        if (PresentationSource.FromVisual(_root) is null) return;
        var dpi = VisualTreeHelper.GetDpi(_root);
        foreach (var panel in _panels())
        {
            if (!panel.IsVisible || panel.ActualWidth <= 0 || !panel.IsDescendantOf(_root)) continue;
            var b = panel.TransformToAncestor(_root).TransformBounds(new Rect(panel.RenderSize));
            b.Inflate(GlassPanel.BlurPad, GlassPanel.BlurPad);
            panel.SetBackdrop(img, new Rect(
                b.X * dpi.DpiScaleX + CapturePadPx, b.Y * dpi.DpiScaleY + CapturePadPx,
                b.Width * dpi.DpiScaleX, b.Height * dpi.DpiScaleY));
        }
    }

    private static BitmapSource? Grab(int x, int y, int w, int h)
    {
        var sdc = GetDC(IntPtr.Zero);
        var mdc = CreateCompatibleDC(sdc);
        var bmp = CreateCompatibleBitmap(sdc, w, h);
        var old = SelectObject(mdc, bmp);
        try
        {
            var ok = BitBlt(mdc, 0, 0, w, h, sdc, x, y, SRCCOPY);
            SelectObject(mdc, old);
            if (!ok) return null;
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(mdc);
            ReleaseDC(IntPtr.Zero, sdc);
        }
    }

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
