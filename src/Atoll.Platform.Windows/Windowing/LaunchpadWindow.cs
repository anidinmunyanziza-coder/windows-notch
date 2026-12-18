using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;
using Key = System.Windows.Input.Key;
using Rect = System.Windows.Rect;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Launchpad: every Start-menu app as a full-screen grid of icons over the
/// blurred desktop, in pages. Type to filter, Enter opens the first match,
/// the wheel or arrow keys turn pages, Esc or a click on empty space closes.
/// </summary>
public sealed class LaunchpadWindow : Window
{
    private const double CellW = 132, CellH = 128, IconSize = 64;
    private static readonly Dictionary<string, BitmapSource?> IconCache = new();
    private static LaunchpadWindow? _open;

    private readonly ILogger? _log;
    private readonly Rect _monitor;
    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly GlassBackdrop _backdrop;
    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly Grid _pageHost = new() { ClipToBounds = false };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<(string Name, string Id)> _all;
    private List<(string Name, string Id)> _shown;
    private int _cols = 7, _rows = 5, _page;
    private DateTime _lastWheel;

    // Two-finger swipes: the page follows the fingers, then snaps to a page.
    private double _swipe;      // px the page has been dragged; + = towards the next page
    private double _wheel;      // vertical scroll gathered towards one page turn
    private readonly DispatcherTimer _swipeEnd = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private bool _closing;

    public static void Toggle(bool glass, ILogger? log)
    {
        if (_open is { } w) { w.Close(); return; }
        _open = new LaunchpadWindow(glass, log);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
        WindowFocus.Take(new WindowInteropHelper(_open).Handle);
    }

    public new void Close()
    {
        if (_closing) return;
        _closing = true;
        base.Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    private LaunchpadWindow(bool glass, ILogger? log)
    {
        _log = log;
        _monitor = HudToast.MonitorUnderCursor();
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "Atoll Launchpad";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");

        _all = AppLauncher.InstalledApps();
        _shown = _all;

        _box = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
            CaretBrush = Brushes.White, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(30, 0, 12, 0),
        };
        _placeholder = new TextBlock
        {
            Text = "Search", Foreground = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), FontSize = 14,
            IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 0, 0),
        };
        var mag = new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13,
            Foreground = Frozen(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(11, 1, 0, 0), IsHitTestVisible = false,
        };
        var field = new Border
        {
            Width = 260, Height = 32, CornerRadius = new CornerRadius(9),
            Background = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderBrush = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0.5),
            Child = new Grid { Children = { mag, _placeholder, _box } },
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 46, 0, 0),
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(field, 0);
        Grid.SetRow(_pageHost, 1);
        Grid.SetRow(_dots, 2);
        _dots.Margin = new Thickness(0, 0, 0, 40);
        layout.Children.Add(field);
        layout.Children.Add(_pageHost);
        layout.Children.Add(_dots);

        _panel = new GlassPanel(Color.FromArgb(0x8C, 0x10, 0x10, 0x14), Color.FromRgb(0x16, 0x16, 0x1A))
        {
            Child = layout, Radius = new CornerRadius(0),
        };
        _root.Children.Add(_panel);
        _root.Opacity = 0;
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass, () => new[] { _panel }) { IntervalMs = System.Threading.Timeout.Infinite };
        _panel.Glass = _backdrop.Enabled;

        _box.TextChanged += (_, _) => Filter();
        PreviewKeyDown += OnKey;
        PreviewMouseWheel += OnWheel;
        // A click on empty space (not a tile, the field or a dot) closes.
        _panel.MouseLeftButtonUp += (_, e) => { if (!e.Handled) Close(); };
        SourceInitialized += (_, _) =>
        {
            Place();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        };
        _swipeEnd.Tick += (_, _) => { _swipeEnd.Stop(); EndSwipe(); };
        Loaded += (_, _) =>
        {
            _backdrop.Refresh(); // one sample: the desktop doesn't move under it
            Layout();
            _root.RenderTransformOrigin = new Point(0.5, 0.5);
            var zoom = new ScaleTransform(1.06, 1.06);
            _root.RenderTransform = zoom;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _root.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            Keyboard.Focus(_box);
            _log?.LogInfo($"Launchpad: {_all.Count} apps, {_cols}x{_rows} per page");
        };
        Deactivated += (_, _) => Close();
        Closed += (_, _) => _backdrop.Dispose();
    }

    private void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        SetWindowPos(h, new IntPtr(-1), (int)_monitor.Left, (int)_monitor.Top, (int)_monitor.Width, (int)_monitor.Height, 0x0010);
    }

    // ------------------------------------------------------------------
    // Pages
    // ------------------------------------------------------------------

    private void Layout()
    {
        var w = _pageHost.ActualWidth > 0 ? _pageHost.ActualWidth : ActualWidth;
        var h = _pageHost.ActualHeight > 0 ? _pageHost.ActualHeight : ActualHeight - 160;
        _cols = Math.Clamp((int)((w - 160) / CellW), 3, 8);
        _rows = Math.Clamp((int)((h - 40) / CellH), 2, 5);
        ShowPage(0, 0);
    }

    private int PerPage => _cols * _rows;
    private int PageCount => Math.Max(1, (int)Math.Ceiling(_shown.Count / (double)PerPage));

    private void ShowPage(int page, int direction)
    {
        _page = Math.Clamp(page, 0, PageCount - 1);
        var grid = new UniformGrid
        {
            Columns = _cols, Rows = _rows, Width = _cols * CellW, Height = _rows * CellH,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var items = _shown.Skip(_page * PerPage).Take(PerPage).ToList();
        foreach (var app in items) grid.Children.Add(Tile(app));

        if (items.Count == 0)
            grid.Children.Add(new TextBlock
            {
                Text = "No apps found", Foreground = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });

        var old = _pageHost.Children.OfType<FrameworkElement>().ToList();
        _pageHost.Children.Add(grid);
        if (direction != 0)
        {
            var slide = new TranslateTransform(direction * 80, 0);
            grid.RenderTransform = slide;
            grid.Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            grid.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        }
        foreach (var o in old) _pageHost.Children.Remove(o);
        BuildDots();
        LoadIcons(items);
    }

    private void BuildDots()
    {
        _dots.Children.Clear();
        _dots.Visibility = PageCount > 1 ? Visibility.Visible : Visibility.Hidden;
        for (var i = 0; i < PageCount; i++)
        {
            var index = i;
            var dot = new Ellipse
            {
                Width = 7, Height = 7, Margin = new Thickness(5, 0, 5, 0), Cursor = Cursors.Hand,
                Fill = Frozen(i == _page ? Colors.White : Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)),
            };
            dot.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowPage(index, Math.Sign(index - _page)); };
            _dots.Children.Add(dot);
        }
    }

    private FrameworkElement Tile((string Name, string Id) app)
    {
        var icon = new Image { Width = IconSize, Height = IconSize, Source = IconCache.GetValueOrDefault(app.Id), Tag = app.Id };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = new TextBlock
        {
            Text = app.Name, Foreground = Brushes.White, FontSize = 12.5, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = CellW - 16, Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(name);
        var scale = new ScaleTransform(1, 1);
        var tile = new Border
        {
            Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = stack,
            RenderTransformOrigin = new Point(0.5, 0.45), RenderTransform = scale, ToolTip = null,
        };
        void To(double s, int ms)
        {
            var a = new DoubleAnimation(s, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        tile.MouseEnter += (_, _) => To(1.08, 140);
        tile.MouseLeave += (_, _) => To(1, 160);
        tile.MouseLeftButtonDown += (_, e) => { To(0.92, 80); e.Handled = true; };
        tile.MouseLeftButtonUp += (_, e) => { e.Handled = true; Launch(app); };
        return tile;
    }

    /// <summary>Icons for the page, one per idle moment so the page shows at once.</summary>
    private void LoadIcons(IEnumerable<(string Name, string Id)> items)
    {
        foreach (var app in items)
        {
            if (IconCache.ContainsKey(app.Id)) continue;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_closing || IconCache.ContainsKey(app.Id)) return;
                var img = ShortcutIcons.ShellIcon($@"shell:AppsFolder\{app.Id}", 128);
                IconCache[app.Id] = img;
                foreach (var g in _pageHost.Children.OfType<UniformGrid>())
                    foreach (var t in g.Children.OfType<Border>())
                        if (t.Child is StackPanel { Children: [Image { Tag: string id } i, ..] } && id == app.Id) i.Source = img;
            });
        }
    }

    // ------------------------------------------------------------------
    // Input
    // ------------------------------------------------------------------

    private void Filter()
    {
        var q = _box.Text.Trim();
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _shown = q.Length == 0
            ? _all
            : _all.Select(a => (App: a, Score: Match(q, a.Name)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => x.App).ToList();
        ShowPage(0, 0);
    }

    /// <summary>Name starts with the text: best; a word starts with it: good;
    /// contains it: fine; otherwise no match.</summary>
    public static int Match(string query, string name)
    {
        if (name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 3;
        if (name.Split(' ', '-', '.', '(').Any(w => w.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))) return 2;
        return name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (_box.Text.Length > 0) _box.Text = ""; else Close();
                e.Handled = true;
                break;
            case Key.Enter when _shown.Count > 0:
                Launch(_shown[Math.Min(_page * PerPage, _shown.Count - 1)]);
                e.Handled = true;
                break;
            case Key.PageDown:
            case Key.Right when _box.Text.Length == 0:
                if (_page < PageCount - 1) ShowPage(_page + 1, 1);
                e.Handled = true;
                break;
            case Key.PageUp:
            case Key.Left when _box.Text.Length == 0:
                if (_page > 0) ShowPage(_page - 1, -1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Up/down scrolling: a mouse notch (120) turns one page; a
    /// touchpad's small steps add up to one, then wait for the gesture to end.</summary>
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if ((DateTime.UtcNow - _lastWheel).TotalMilliseconds < 380) { _wheel = 0; return; } // one page per flick
        _wheel -= e.Delta;
        if (Math.Abs(_wheel) < 120) return;
        var dir = Math.Sign(_wheel);
        _wheel = 0;
        _lastWheel = DateTime.UtcNow;
        Turn(dir);
    }

    private void Turn(int dir)
    {
        if (dir > 0 && _page < PageCount - 1) ShowPage(_page + 1, 1);
        else if (dir < 0 && _page > 0) ShowPage(_page - 1, -1);
        else Settle(); // already on the first or last page
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (msg == WM_MOUSEHWHEEL)
        {
            OnSideways((short)((long)wParam >> 16 & 0xFFFF));
            handled = true;
            return new IntPtr(1);
        }
        return IntPtr.Zero;
    }

    /// <summary>Two-finger sideways swipe (or a tilt wheel): + scrolls right,
    /// towards the next page. The page follows, with a rubber band past the ends.</summary>
    private void OnSideways(int delta)
    {
        if (CurrentGrid() is not { } grid) return;
        _swipe += delta * 1.4;
        var atEnd = _swipe > 0 ? _page >= PageCount - 1 : _page <= 0;
        var shown = atEnd ? Math.Sign(_swipe) * Math.Sqrt(Math.Abs(_swipe)) * 6 : _swipe;
        if (grid.RenderTransform is not TranslateTransform t || t.IsFrozen) grid.RenderTransform = t = new TranslateTransform();
        t.BeginAnimation(TranslateTransform.XProperty, null);
        t.X = -shown;
        grid.Opacity = 1 - Math.Min(0.5, Math.Abs(shown) / Math.Max(1, ActualWidth) * 1.5);
        _swipeEnd.Stop();
        _swipeEnd.Start();
    }

    private void EndSwipe()
    {
        var dir = Math.Sign(_swipe);
        var far = Math.Abs(_swipe) > Math.Max(80, ActualWidth * 0.12);
        _swipe = 0;
        if (far) Turn(dir); else Settle();
    }

    /// <summary>Springs the page back into place after a short swipe.</summary>
    private void Settle()
    {
        _swipe = 0;
        if (CurrentGrid() is not { RenderTransform: TranslateTransform t } grid) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        grid.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    private UniformGrid? CurrentGrid() => _pageHost.Children.OfType<UniformGrid>().LastOrDefault();

    private void Launch((string Name, string Id) app)
    {
        var error = ShortcutLauncher.Launch(DockShortcut.Create(ShortcutKind.App, app.Name, app.Id));
        _log?.LogInfo(error is null ? $"Launchpad: opened {app.Name}" : $"Launchpad: {error}");
        Close();
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
