using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;
using Key = System.Windows.Input.Key;
using Rect = System.Windows.Rect;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Spotlight: a liquid-glass search bar in the middle of the screen for apps,
/// files, maths, unit conversion and web search. Up/Down picks, Enter opens,
/// Ctrl+Enter shows a file in its folder, Esc closes.
/// </summary>
public sealed class SpotlightWindow : Window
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

    private const double W = 640;
    private const int MaxRows = 9;
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Brush Muted = Frozen(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Selected = Frozen(Color.FromArgb(0xD8, 0x0A, 0x84, 0xFF));
    private static readonly Brush Divider = Frozen(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    private static SpotlightWindow? _open;

    private readonly ILogger? _log;
    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly GlassBackdrop _backdrop;
    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly Border _divider = new() { Height = 1, Background = Divider, Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Margin = new Thickness(8, 6, 8, 8) };
    private readonly DispatcherTimer _fileDelay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly Rect _monitor;
    private readonly DateTime _openedAt = DateTime.UtcNow;
    private List<SpotResult> _results = new();
    private int _sel;
    private CancellationTokenSource? _cts;

    public static void Toggle(bool glass, ILogger? log)
    {
        if (_open is { } w) { w.Close(); return; }
        _open = new SpotlightWindow(glass, log);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
    }

    private SpotlightWindow(bool glass, ILogger? log)
    {
        _log = log;
        _monitor = HudToast.MonitorUnderCursor();
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Atoll Spotlight";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");

        _box = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
            CaretBrush = Brushes.White, FontSize = 22, VerticalContentAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("SF Pro Display, Segoe UI Variable Display, Segoe UI"),
            SelectionBrush = Selected,
        };
        _placeholder = new TextBlock
        {
            Text = "Spotlight Search", Foreground = Frozen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)), FontSize = 22,
            FontFamily = _box.FontFamily, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };
        var field = new Grid();
        field.Children.Add(_placeholder);
        field.Children.Add(_box);
        var mag = new TextBlock
        {
            Text = "", FontFamily = Icons, FontSize = 20, Foreground = Muted,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        var bar = new DockPanel { Margin = new Thickness(18, 13, 18, 13) };
        DockPanel.SetDock(mag, Dock.Left);
        bar.Children.Add(mag);
        bar.Children.Add(field);

        var body = new StackPanel { Width = W };
        body.Children.Add(bar);
        body.Children.Add(_divider);
        body.Children.Add(_rows);
        _rows.Visibility = Visibility.Collapsed;

        _panel = new GlassPanel(Color.FromArgb(0x70, 0x1C, 0x1C, 0x1E), Color.FromRgb(0x1C, 0x1C, 0x1E))
        {
            Child = body, Margin = new Thickness(GlassPanel.BlurPad / 2), Radius = new CornerRadius(22),
        };
        _root.Children.Add(_panel);
        _root.Opacity = 0;
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass, () => new[] { _panel }) { IntervalMs = 200 };
        _panel.Glass = _backdrop.Enabled;

        _box.TextChanged += (_, _) => OnQuery();
        _fileDelay.Tick += async (_, _) =>
        {
            _fileDelay.Stop();
            var q = _box.Text;
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var files = await SpotlightSearch.FilesAsync(q, 5, ct);
            if (ct.IsCancellationRequested || q != _box.Text) return;
            var instant = _results.Where(r => r.Kind is not (SpotKind.File or SpotKind.Folder or SpotKind.Web)).ToList();
            Show(instant.Concat(files).Append(SpotlightSearch.Web(q)).ToList(), keepSelection: true);
        };
        PreviewKeyDown += OnKey;
        SourceInitialized += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        Loaded += (_, _) =>
        {
            _backdrop.Refresh();
            _root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            Keyboard.Focus(_box);
        };
        Deactivated += (_, _) => { if ((DateTime.UtcNow - _openedAt).TotalMilliseconds > 300) Close(); };
        Closed += (_, _) => { _cts?.Cancel(); _fileDelay.Stop(); _backdrop.Dispose(); };
    }

    private void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int x = (int)(_monitor.Left + (_monitor.Width - w) / 2);
        int y = (int)(_monitor.Top + _monitor.Height * 0.2);
        SetWindowPos(h, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010);
    }

    // ------------------------------------------------------------------
    // Searching
    // ------------------------------------------------------------------

    private void OnQuery()
    {
        var q = _box.Text;
        _placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _cts?.Cancel();
        _fileDelay.Stop();
        if (q.Trim().Length == 0) { Show(new List<SpotResult>(), false); return; }
        var list = SpotlightSearch.Instant(q);
        list.Add(SpotlightSearch.Web(q));
        Show(list, keepSelection: false);
        _fileDelay.Start();
    }

    private void Show(List<SpotResult> results, bool keepSelection)
    {
        var selected = keepSelection && _sel < _results.Count ? _results[_sel] : null;
        _results = results.Take(MaxRows).ToList();
        _sel = selected is null ? 0 : Math.Max(0, _results.FindIndex(r => r == selected));
        _rows.Children.Clear();
        for (var i = 0; i < _results.Count; i++) _rows.Children.Add(Row(_results[i], i));
        var any = _results.Count > 0;
        _rows.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _divider.Visibility = _rows.Visibility;
        Highlight();
    }

    private UIElement Row(SpotResult r, int index)
    {
        FrameworkElement icon = r.Kind switch
        {
            SpotKind.Calc or SpotKind.Convert => GlyphIcon(r.Kind == SpotKind.Calc ? "" : ""),
            SpotKind.Web => GlyphIcon(""),
            _ => new Image { Width = 26, Height = 26, Source = IconFor(r) },
        };
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var title = new TextBlock
        {
            Text = r.Title, Foreground = Brushes.White, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var sub = new TextBlock
        {
            Text = r.Sub, Foreground = Muted, FontSize = 12, Margin = new Thickness(12, 0, 0, 0), MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        var line = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(sub, Dock.Right);
        line.Children.Add(icon);
        line.Children.Add(sub);
        line.Children.Add(title);
        var row = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 12, 7), Child = line,
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        row.MouseEnter += (_, _) => { _sel = index; Highlight(); };
        row.MouseLeftButtonUp += (_, _) => Launch(r, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        return row;
    }

    private static ImageSource? IconFor(SpotResult r)
    {
        var source = r.Kind switch
        {
            SpotKind.App => $@"shell:AppsFolder\{r.Target}",
            SpotKind.System => SystemShortcuts.Find(r.Target)?.IconSource,
            _ => r.Target,
        };
        return string.IsNullOrEmpty(source) ? null : ShortcutIcons.ShellIcon(source, 48);
    }

    private static FrameworkElement GlyphIcon(string g) => new Border
    {
        Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = Divider,
        Child = new TextBlock
        {
            Text = g, FontFamily = Icons, FontSize = 14, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private void Highlight()
    {
        for (var i = 0; i < _rows.Children.Count; i++)
            ((Border)_rows.Children[i]).Background = i == _sel ? Selected : Brushes.Transparent;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Down when _results.Count > 0:
                _sel = (_sel + 1) % _results.Count;
                Highlight();
                e.Handled = true;
                break;
            case Key.Up when _results.Count > 0:
                _sel = (_sel - 1 + _results.Count) % _results.Count;
                Highlight();
                e.Handled = true;
                break;
            case Key.Enter when _results.Count > 0:
                Launch(_results[_sel], Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                e.Handled = true;
                break;
        }
    }

    // ------------------------------------------------------------------
    // Opening
    // ------------------------------------------------------------------

    private void Launch(SpotResult r, bool reveal)
    {
        _log?.LogInfo($"Spotlight: {r.Kind}");
        Close();
        try
        {
            switch (r.Kind)
            {
                case SpotKind.Calc or SpotKind.Convert:
                    Clipboard.SetText(r.Target);
                    HudToast.Shared.Show("Copied", r.Target, null, Colors.White);
                    break;
                case SpotKind.App:
                    ShortcutLauncher.Launch(DockShortcut.Create(ShortcutKind.App, r.Title, r.Target));
                    break;
                case SpotKind.System:
                    ShortcutLauncher.Launch(DockShortcut.Create(ShortcutKind.System, r.Title, r.Target));
                    break;
                case SpotKind.File or SpotKind.Folder when reveal:
                    Process.Start("explorer.exe", $"/select,\"{r.Target}\"");
                    break;
                default: // files, folders, web
                    Process.Start(new ProcessStartInfo(r.Target) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception ex) { _log?.LogWarn($"Spotlight: {ex.Message}"); }
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
