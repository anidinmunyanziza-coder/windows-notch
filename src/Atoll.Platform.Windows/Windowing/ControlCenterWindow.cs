using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Atoll.Core.Contracts;
using Rect = System.Windows.Rect;
using Key = System.Windows.Input.Key;
using Atoll.Core.Models;
using Atoll.Platform.Windows.Interop;
using Windows.Devices.Radios;
using ILogger = Atoll.Core.Contracts.ILogger;
using Path = System.Windows.Shapes.Path;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Mac-style Control Center: a liquid-glass panel at the top right with
/// Wi-Fi, Bluetooth, microphone, Do Not Disturb, dark mode and Keep Awake
/// switches, display and sound sliders, now playing, and quick buttons.
/// Esc, a click elsewhere or the hotkey again closes it.
/// </summary>
public sealed class ControlCenterWindow : Window
{
    private bool _closing;

    /// <summary>Closes once: losing focus while closing would close it again, which WPF forbids.</summary>
    public new void Close()
    {
        if (_closing) return;
        _closing = true;
        base.Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true; // also when Windows closes it (Alt+F4)
        base.OnClosing(e);
    }

    private const double W = 340;
    private const double Gap = 10;
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Brush ModuleBg = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly Brush ModuleBgSolid = Frozen(Color.FromRgb(0x2A, 0x2A, 0x2E));
    private static readonly Brush OffDot = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly Brush OnBlue = Frozen(Color.FromRgb(0x0A, 0x84, 0xFF));
    private static readonly Brush Muted = Frozen(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));

    private static ControlCenterWindow? _open;

    private readonly IMediaService? _media;
    private readonly Func<NotchWindow?> _notch;
    private readonly ILogger? _log;
    private readonly Action _liveText;
    private readonly bool _glass;
    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly GlassBackdrop _backdrop;
    private readonly StackPanel _body = new() { Margin = new Thickness(12) };
    private readonly Rect _monitor;
    private readonly DateTime _openedAt = DateTime.UtcNow;

    /// <summary>Opens Control Center on the screen under the pointer, or closes it if open.</summary>
    public static void Toggle(IMediaService? media, Func<NotchWindow?> notch, Action liveText, bool glass, ILogger? log)
    {
        if (_open is { } w)
        {
            // A click on the hotkey's button while open would land here too: close.
            w.Close();
            return;
        }
        _open = new ControlCenterWindow(media, notch, liveText, glass, log);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
        WindowFocus.Take(new WindowInteropHelper(_open).Handle); // also when opened from a hot corner
    }

    private ControlCenterWindow(IMediaService? media, Func<NotchWindow?> notch, Action liveText, bool glass, ILogger? log)
    {
        _media = media;
        _notch = notch;
        _liveText = liveText;
        _log = log;
        _monitor = HudToast.MonitorUnderCursor();

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Atoll Control Center";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");

        _panel = new GlassPanel(Color.FromArgb(0x66, 0x1C, 0x1C, 0x1E), Color.FromRgb(0x16, 0x16, 0x18))
        {
            Child = _body, Width = W, Margin = new Thickness(GlassPanel.BlurPad / 2), Radius = new CornerRadius(26),
        };
        _root.Children.Add(_panel);
        _root.Opacity = 0;
        _root.RenderTransform = new ScaleTransform(0.96, 0.96);
        _root.RenderTransformOrigin = new Point(1, 0);
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass, () => new[] { _panel }) { IntervalMs = 250 };
        _glass = _backdrop.Enabled;
        _panel.Glass = _glass;

        Build();

        SourceInitialized += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        Loaded += (_, _) =>
        {
            _backdrop.Refresh();
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            _root.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            var grow = new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            ((ScaleTransform)_root.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            ((ScaleTransform)_root.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Deactivated += (_, _) =>
        {
            // Ignore the brief focus change while Windows hands focus over.
            if ((DateTime.UtcNow - _openedAt).TotalMilliseconds > 300) Close();
        };
        Closed += (_, _) => _backdrop.Dispose();
    }

    private void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int pad = (int)(GlassPanel.BlurPad / 2 * dpi.DpiScaleX);
        int x = (int)(_monitor.Right - w - 10 * dpi.DpiScaleX + pad);
        int y = (int)(_monitor.Top + 8 * dpi.DpiScaleY - pad);
        SetWindowPos(h, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010);
    }

    // ------------------------------------------------------------------
    // Layout
    // ------------------------------------------------------------------

    private void Build()
    {
        var inner = W - 24;
        var half = (inner - Gap) / 2;

        // Row 1: connectivity block | Focus + two squares.
        var row1 = new Grid { Margin = new Thickness(0, 0, 0, Gap) };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(half) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(half) });

        var conn = new StackPanel { Margin = new Thickness(10, 10, 8, 10) };
        conn.Children.Add(RadioRow(RadioKind.WiFi, "", "Wi-Fi"));
        conn.Children.Add(RadioRow(RadioKind.Bluetooth, "", "Bluetooth"));
        conn.Children.Add(MicRow());
        row1.Children.Add(Module(conn));

        var right = new StackPanel();
        right.Children.Add(FocusModule());
        var squares = new Grid { Margin = new Thickness(0, Gap, 0, 0) };
        squares.ColumnDefinitions.Add(new ColumnDefinition());
        squares.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
        squares.ColumnDefinitions.Add(new ColumnDefinition());
        var dark = Square(DarkGlyph(), "Dark mode", SystemToggles.DarkMode, on =>
        {
            SystemToggles.DarkMode = on;
            _log?.LogInfo($"Control Center: dark mode {(on ? "on" : "off")}");
            return on;
        });
        squares.Children.Add(dark);
        var awake = Square(CupGlyph(), "Keep Awake", KeepAwake.IsOn, on =>
        {
            var n = _notch();
            if (n is null) return !on;
            n.SetKeepAwake(on);
            return KeepAwake.IsOn;
        });
        Grid.SetColumn(awake, 2);
        squares.Children.Add(awake);
        right.Children.Add(squares);
        Grid.SetColumn(right, 2);
        row1.Children.Add(right);
        _body.Children.Add(row1);

        // Sliders.
        if (SystemToggles.Brightness is { } b)
        {
            DispatcherTimer? pending = null;
            int target = b;
            _body.Children.Add(SliderModule("Display", "", b / 100.0, v =>
            {
                // WMI is slow: apply at most every 120 ms while dragging.
                target = (int)Math.Round(v * 100);
                if (pending is not null) return;
                pending = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                pending.Tick += (_, _) =>
                {
                    pending!.Stop();
                    pending = null;
                    var t = target;
                    Task.Run(() => SystemToggles.SetBrightness(t));
                };
                pending.Start();
            }));
        }
        _body.Children.Add(SoundModule());

        // Now playing.
        if (_media?.CurrentState is { IsPlayerIdle: false } st && !string.IsNullOrEmpty(st.Title))
            _body.Children.Add(NowPlaying(st));

        // Quick buttons.
        var quick = new UniformGrid { Rows = 1, Columns = 6 };
        quick.Children.Add(RoundButton(MoonFillGlyph(), "Night light settings", () => OpenUri("ms-settings:nightlight")));
        quick.Children.Add(RoundButton(LeafGlyph(), "Energy saver settings", () => OpenUri("ms-settings:batterysaver")));
        quick.Children.Add(RoundButton(SnipGlyph(), "Screenshot", () => { Close(); PressKeys(0x5B, 0x10, 0x53); }));
        quick.Children.Add(RoundButton(TextGlyph(), "Live Text", () => { Close(); _liveText(); }));
        quick.Children.Add(RoundButton(Glyph(ScreenRecorder.Shared.IsRecording ? "\uE71A" : "\uE7C8", 16),
            ScreenRecorder.Shared.IsRecording ? "Stop recording" : "Record screen",
            () => { Close(); ScreenRecorder.Shared.Toggle(); }));
        quick.Children.Add(RoundButton(Glyph("", 16), "Lock", () => { Close(); LockWorkStation(); }));
        _body.Children.Add(quick);
    }

    private Border Module(UIElement child, double? height = null) => new()
    {
        Background = _glass ? ModuleBg : ModuleBgSolid,
        CornerRadius = new CornerRadius(18), Child = child,
        Height = height ?? double.NaN,
    };

    // ------------------------------------------------------------------
    // Toggles
    // ------------------------------------------------------------------

    private FrameworkElement RadioRow(RadioKind kind, string glyph, string label)
    {
        var (row, dot, sub) = ToggleRow(Glyph(glyph, 14), label, "…");
        bool? state = null;
        async void Load()
        {
            state = await SystemToggles.GetRadioAsync(kind);
            Apply();
        }
        void Apply()
        {
            dot.Background = state == true ? OnBlue : OffDot;
            sub.Text = state switch
            {
                null => "Not available",
                true when kind == RadioKind.WiFi => NetworkMonitor.Shared.Current is { Online: true, Wlan: true, Name: { } n } ? n : "On",
                true => "On",
                false => "Off",
            };
            row.Opacity = state is null ? 0.5 : 1;
        }
        row.MouseLeftButtonUp += async (_, _) =>
        {
            if (state is not { } on) return;
            state = !on;
            Apply();
            var ok = await SystemToggles.SetRadioAsync(kind, !on);
            _log?.LogInfo($"Control Center: {label} {(!on ? "on" : "off")}{(ok ? "" : " (refused)")}");
            if (!ok) { state = on; Apply(); sub.Text = "Windows said no"; }
        };
        Load();
        return row;
    }

    private FrameworkElement MicRow()
    {
        var (row, dot, sub) = ToggleRow(Glyph("", 14), "Microphone", "");
        void Apply()
        {
            var muted = VolumeMonitor.MicMuted;
            dot.Background = muted == false ? OnBlue : OffDot;
            sub.Text = muted switch { null => "No microphone", true => "Muted", false => "On" };
            row.Opacity = muted is null ? 0.5 : 1;
        }
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (VolumeMonitor.MicMuted is not { } muted) return;
            VolumeMonitor.MicMuted = !muted;
            _log?.LogInfo($"Control Center: microphone {(!muted ? "muted" : "on")}");
            Apply();
        };
        Apply();
        return row;
    }

    private static (Border row, Border dot, TextBlock sub) ToggleRow(UIElement icon, string label, string sub)
    {
        var dot = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = OffDot,
            Child = icon, VerticalAlignment = VerticalAlignment.Center,
        };
        var subText = new TextBlock { Text = sub, Foreground = Muted, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        text.Children.Add(subText);
        var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(dot, Dock.Left);
        line.Children.Add(dot);
        line.Children.Add(text);
        var row = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = line };
        return (row, dot, subText);
    }

    private FrameworkElement FocusModule()
    {
        var (row, dot, sub) = ToggleRow(Glyph("", 14), "Do Not Disturb", "");
        void Apply()
        {
            var on = FocusMonitor.Shared.IsOn;
            dot.Background = on ? Frozen(Color.FromRgb(0x5E, 0x5C, 0xE6)) : OffDot;
            sub.Text = on ? "On" : "Off";
        }
        Apply();
        row.ToolTip = "Opens Windows notifications, where Do Not Disturb is";
        row.MouseLeftButtonUp += (_, _) => { Close(); PressKeys(0x5B, 0x4E); };
        row.Padding = new Thickness(10, 7, 8, 7);
        return Module(row, 61);
    }

    /// <summary>A square switch tile; <paramref name="toggle"/> returns the new state.</summary>
    private Border Square(UIElement icon, string label, bool on, Func<bool, bool> toggle)
    {
        var dot = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = icon,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = label, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0),
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(dot);
        stack.Children.Add(text);
        var tile = Module(stack, 72);
        tile.Cursor = Cursors.Hand;
        void Apply() => dot.Background = on ? OnBlue : OffDot;
        tile.MouseLeftButtonUp += (_, _) => { on = toggle(!on); Apply(); };
        Apply();
        return tile;
    }

    // ------------------------------------------------------------------
    // Sliders
    // ------------------------------------------------------------------

    /// <summary>Whether the per-app list is open; kept between openings.</summary>
    private static bool _mixerOpen = true;

    /// <summary>The Sound slider, plus each app's own volume and mute under it
    /// (Windows' volume mixer). A browser is one row: Windows doesn't split tabs.</summary>
    private FrameworkElement SoundModule()
    {
        var apps = AppVolumes.List(6);
        var stack = new StackPanel { Margin = new Thickness(12, 9, 12, 12) };

        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 7), Background = Brushes.Transparent };
        var chevron = Glyph(_mixerOpen ? "\uE70E" : "\uE70D", 10, Muted);
        var toggle = new Border
        {
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = apps.Count == 1 ? "1 app" : $"{apps.Count} apps", Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) },
                    chevron,
                },
            },
            Background = Brushes.Transparent, Cursor = Cursors.Hand, Padding = new Thickness(6, 0, 2, 0),
            Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
        };
        DockPanel.SetDock(toggle, Dock.Right);
        head.Children.Add(toggle);
        head.Children.Add(new TextBlock { Text = "Sound", Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(head);
        stack.Children.Add(Track(VolumeMonitor.Shared.Volume, v => VolumeMonitor.Shared.SetVolume((float)v), 26, "\uE767"));

        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = _mixerOpen ? Visibility.Visible : Visibility.Collapsed };
        foreach (var app in apps) list.Children.Add(AppRow(app));
        stack.Children.Add(list);
        toggle.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _mixerOpen = !_mixerOpen;
            list.Visibility = _mixerOpen ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = _mixerOpen ? "\uE70E" : "\uE70D";
        };

        var m = Module(stack);
        m.Margin = new Thickness(0, 0, 0, Gap);
        return m;
    }

    private FrameworkElement AppRow(AppAudio app)
    {
        FrameworkElement icon = app.ExePath is { } p && ShortcutIcons.ShellIcon(p, 48) is { } img
            ? new Image { Source = img, Width = 20, Height = 20 }
            : Glyph(app.IsSystemSounds ? "\uE7F4" : "\uE8D6", 14, Brushes.White);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(2, 0, 8, 0);
        var name = new TextBlock
        {
            Text = app.Name, Foreground = Brushes.White, FontSize = 11.5, Width = 78,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = app.Name,
        };
        var muted = app.Muted;
        var glyph = Glyph(muted ? "\uE74F" : "\uE767", 13, muted ? Frozen(Color.FromRgb(0xFF, 0x45, 0x3A)) : Muted);
        Grid track = null!;
        track = Track(app.Volume, v =>
        {
            app.Volume = (float)v;
            if (muted && v > 0) SetMute(false);
        }, 16, null);
        track.Opacity = muted ? 0.45 : 1;
        void SetMute(bool on)
        {
            muted = on;
            app.Muted = on;
            glyph.Text = on ? "\uE74F" : "\uE767";
            glyph.Foreground = on ? Frozen(Color.FromRgb(0xFF, 0x45, 0x3A)) : Muted;
            track.Opacity = on ? 0.45 : 1;
        }
        var mute = IconButton(glyph, () => SetMute(!muted));
        mute.Width = mute.Height = 26;
        mute.ToolTip = muted ? $"Unmute {app.Name}" : $"Mute {app.Name}";
        mute.Margin = new Thickness(4, 0, -4, 0);

        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Opacity = app.IsActive ? 1 : 0.7 };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(name, Dock.Left);
        DockPanel.SetDock(mute, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(name);
        row.Children.Add(mute);
        row.Children.Add(track);
        return row;
    }

    /// <summary>A rounded white-fill slider, 0–1.</summary>
    private Grid Track(double value, Action<double> changed, double H, string? glyph)
    {
        var fill = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Grid { Height = H, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { Background = OffDot, CornerRadius = new CornerRadius(H / 2) });
        track.Children.Add(fill);
        if (glyph is not null)
        {
            var icon = Glyph(glyph, 13, Frozen(Color.FromRgb(0x48, 0x48, 0x4A)));
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(8, 0, 0, 0);
            track.Children.Add(icon);
        }
        void Show(double v) => fill.Width = Math.Max(H, H + (track.ActualWidth - H) * Math.Clamp(v, 0, 1));
        double At(MouseEventArgs e) => Math.Clamp((e.GetPosition(track).X - H / 2) / Math.Max(1, track.ActualWidth - H), 0, 1);
        track.SizeChanged += (_, _) => Show(value);
        track.MouseLeftButtonDown += (_, e) => { track.CaptureMouse(); value = At(e); Show(value); changed(value); e.Handled = true; };
        track.MouseMove += (_, e) =>
        {
            if (!track.IsMouseCaptured) return;
            value = At(e);
            Show(value);
            changed(value);
        };
        track.MouseLeftButtonUp += (_, _) => track.ReleaseMouseCapture();
        return track;
    }

    private FrameworkElement SliderModule(string label, string glyph, double value, Action<double> changed)
    {
        const double H = 26;
        var fill = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left };
        var icon = Glyph(glyph, 13, Frozen(Color.FromRgb(0x48, 0x48, 0x4A)));
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(8, 0, 0, 0);
        var track = new Grid { Height = H, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        track.Children.Add(new Border { Background = OffDot, CornerRadius = new CornerRadius(H / 2) });
        track.Children.Add(fill);
        track.Children.Add(icon);

        void Show(double v) => fill.Width = Math.Max(H, H + (track.ActualWidth - H) * Math.Clamp(v, 0, 1));
        double At(MouseEventArgs e) => Math.Clamp((e.GetPosition(track).X - H / 2) / Math.Max(1, track.ActualWidth - H), 0, 1);
        track.SizeChanged += (_, _) => Show(value);
        track.MouseLeftButtonDown += (_, e) => { track.CaptureMouse(); value = At(e); Show(value); changed(value); e.Handled = true; };
        track.MouseMove += (_, e) =>
        {
            if (!track.IsMouseCaptured) return;
            value = At(e);
            Show(value);
            changed(value);
        };
        track.MouseLeftButtonUp += (_, _) => track.ReleaseMouseCapture();

        var stack = new StackPanel { Margin = new Thickness(12, 9, 12, 12) };
        stack.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 7) });
        stack.Children.Add(track);
        var m = Module(stack);
        m.Margin = new Thickness(0, 0, 0, Gap);
        return m;
    }

    // ------------------------------------------------------------------
    // Now playing
    // ------------------------------------------------------------------

    private FrameworkElement NowPlaying(MediaPlaybackState st)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = st.Title, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = st.Artist ?? "", Foreground = Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });

        var playing = st.IsPlaying;
        var playGlyph = Glyph(playing ? "" : "", 16);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(IconButton(Glyph("", 14), () => _ = _media!.SendCommandAsync(MediaCommand.Previous)));
        buttons.Children.Add(IconButton(playGlyph, () =>
        {
            _ = _media!.SendCommandAsync(MediaCommand.PlayPause);
            playing = !playing;
            playGlyph.Text = playing ? "" : "";
        }));
        buttons.Children.Add(IconButton(Glyph("", 14), () => _ = _media!.SendCommandAsync(MediaCommand.Next)));

        var row = new DockPanel { Margin = new Thickness(14, 10, 8, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(text);
        var m = Module(row);
        m.Margin = new Thickness(0, 0, 0, Gap);
        return m;
    }

    private static Border IconButton(UIElement content, Action click)
    {
        var b = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, Child = content,
        };
        b.MouseEnter += (_, _) => b.Background = OffDot;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private Border RoundButton(UIElement content, string tip, Action click)
    {
        var b = new Border
        {
            Width = 50, Height = 50, CornerRadius = new CornerRadius(25),
            Background = _glass ? ModuleBg : ModuleBgSolid, Cursor = Cursors.Hand, ToolTip = tip, Child = content,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var normal = b.Background;
        b.MouseEnter += (_, _) => b.Background = OffDot;
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    // ------------------------------------------------------------------
    // Icons
    // ------------------------------------------------------------------

    private static TextBlock Glyph(string g, double size, Brush? color = null) => new()
    {
        Text = g, FontFamily = Icons, FontSize = size, Foreground = color ?? Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private static FrameworkElement PathIcon(string data, bool fill = false, double size = 18)
    {
        var p = new Path
        {
            Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = 1.6, Stretch = Stretch.None,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Fill = fill ? Brushes.White : null,
        };
        return new Viewbox
        {
            Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { p } },
        };
    }

    private static FrameworkElement DarkGlyph() => PathIcon("M 12,3.5 A 8.5,8.5 0 1 1 11.99,3.5 Z M 12,3.5 V 20.5 A 8.5,8.5 0 0 0 12,3.5 Z", size: 16);
    private static FrameworkElement CupGlyph() => PathIcon("M 5,10 H 16 V 15 A 4,4 0 0 1 12,19 H 9 A 4,4 0 0 1 5,15 Z M 16,11.5 H 17.5 A 2,2 0 0 1 17.5,15.5 H 16 M 9,4 V 7 M 12,4 V 7", size: 16);
    private static FrameworkElement MoonFillGlyph() => PathIcon("M 15.5,4 A 8,8 0 1 0 20,15 A 6.5,6.5 0 0 1 15.5,4 Z", fill: true);
    private static FrameworkElement LeafGlyph() => PathIcon("M 5,19 C 5,10 10,5 19,5 C 19,14 14,19 5,19 Z M 5,19 L 13,11");
    private static FrameworkElement SnipGlyph() => PathIcon("M 4,8 V 4 H 8 M 16,4 H 20 V 8 M 20,16 V 20 H 16 M 8,20 H 4 V 16");
    private static FrameworkElement TextGlyph() => PathIcon("M 4,8 V 5 H 20 V 8 M 12,5 V 19 M 9,19 H 15 M 2,2 H 5 M 2,2 V 5 M 22,2 H 19 M 22,2 V 5 M 2,22 H 5 M 2,22 V 19 M 22,22 H 19 M 22,22 V 19");

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private void OpenUri(string uri)
    {
        Close();
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { _log?.LogWarn($"Control Center: {ex.Message}"); }
    }

    private static void PressKeys(params byte[] vk)
    {
        foreach (var k in vk) keybd_event(k, 0, k == 0x5B ? 0x1u : 0u, UIntPtr.Zero);
        for (var i = vk.Length - 1; i >= 0; i--) keybd_event(vk[i], 0, (vk[i] == 0x5B ? 0x1u : 0u) | 0x2, UIntPtr.Zero);
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
