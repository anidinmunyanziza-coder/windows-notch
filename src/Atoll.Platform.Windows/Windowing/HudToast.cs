using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>Where a <see cref="HudToast"/> sits on its monitor.</summary>
public enum HudSpot { BottomCenter, TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// A small liquid-glass capsule that pops up for a moment and fades: "Text
/// copied" for Live Text, the action name for a hot corner. Doesn't take
/// focus or clicks.
/// </summary>
public sealed class HudToast : Window
{
    private static HudToast? _shared;
    public static HudToast Shared => _shared ??= new HudToast();

    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly Path _icon = new()
    {
        Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 1.8,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
    };
    private readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.Medium };
    private readonly TextBlock _sub = new()
    {
        Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF)), FontSize = 12,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300,
    };
    private readonly DispatcherTimer _hide = new();
    private readonly GlassBackdrop _backdrop;
    private IntPtr _hwnd;

    private HudToast()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Atoll toast";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_sub);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 10, 18, 11) };
        row.Children.Add(_icon);
        row.Children.Add(text);

        _panel = new GlassPanel(Color.FromArgb(0x70, 0x1C, 0x1C, 0x1E), Color.FromRgb(0x1C, 0x1C, 0x1E))
        {
            Child = row, Margin = new Thickness(20),
        };
        _panel.SizeChanged += (_, e) => _panel.Radius = new CornerRadius(e.NewSize.Height / 2);
        _root.Children.Add(_panel);
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass: true, () => new[] { _panel }) { IntervalMs = 120 };
        _panel.Glass = _backdrop.Enabled;

        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) => { if (_root.Opacity == 0) { Hide(); _backdrop.IntervalMs = Timeout; } };
            _root.BeginAnimation(OpacityProperty, fade);
        };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(_hwnd, -20, GetWindowLong(_hwnd, -20) | 0x80 | 0x20 | 0x08000000); // tool, click-through, no activate
        };
        SizeChanged += (_, _) => Place();
    }

    private const int Timeout = System.Threading.Timeout.Infinite;
    private HudSpot _spot;
    private Rect _monitor; // device pixels

    /// <summary>Shows the toast on the monitor under the cursor.</summary>
    public void Show(string title, string? sub, Geometry? icon, Color tint, HudSpot spot = HudSpot.BottomCenter, double seconds = 2.2)
    {
        _title.Text = title;
        _sub.Text = sub ?? "";
        _sub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
        _icon.Data = icon;
        _icon.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        _icon.Stroke = new SolidColorBrush(tint);
        _spot = spot;
        _monitor = MonitorUnderCursor();

        _root.BeginAnimation(OpacityProperty, null);
        _root.Opacity = 0;
        if (!IsVisible) Show();
        Place();
        _backdrop.IntervalMs = 120;
        _backdrop.Refresh();
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)) { BeginTime = TimeSpan.FromMilliseconds(60) });
        _hide.Stop();
        _hide.Interval = TimeSpan.FromSeconds(seconds);
        _hide.Start();
    }

    private void Place()
    {
        if (_hwnd == IntPtr.Zero || _monitor.Width <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        var m = _monitor;
        int edge = (int)(14 * dpi.DpiScaleX), bottomGap = (int)(70 * dpi.DpiScaleY);
        var (x, y) = _spot switch
        {
            HudSpot.TopLeft => (m.Left + edge - 20 * dpi.DpiScaleX, m.Top + edge - 20 * dpi.DpiScaleY),
            HudSpot.TopRight => (m.Right - w - edge + 20 * dpi.DpiScaleX, m.Top + edge - 20 * dpi.DpiScaleY),
            HudSpot.BottomLeft => (m.Left + edge - 20 * dpi.DpiScaleX, m.Bottom - h - bottomGap),
            HudSpot.BottomRight => (m.Right - w - edge + 20 * dpi.DpiScaleX, m.Bottom - h - bottomGap),
            _ => (m.Left + (m.Width - w) / 2, m.Bottom - h - bottomGap),
        };
        SetWindowPos(_hwnd, new IntPtr(-1), (int)x, (int)y, 0, 0, 0x0001 | 0x0010); // no size, no activate
    }

    public static Rect MonitorUnderCursor()
    {
        GetCursorPos(out var p);
        var mon = MonitorFromPoint(p, 2);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref info)) return new Rect(0, 0, 1920, 1080);
        var r = info.rcMonitor;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
