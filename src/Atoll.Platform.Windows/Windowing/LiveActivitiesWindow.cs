using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Live Activities: small liquid-glass capsules that float on top with live
/// scores for teams you follow and a flight you're tracking. Appears only
/// while there's something to show; drag it anywhere.
/// </summary>
public sealed class LiveActivitiesWindow : Window
{
    private const double W = 300;
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Brush Muted = Frozen(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
    private static readonly Brush LiveRed = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
    private static readonly Brush Divider = Frozen(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

    private readonly IReadOnlyList<string> _teams;
    private readonly string _flight;
    private readonly ILogger? _log;
    private readonly Action<Point> _moved;
    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly GlassBackdrop _backdrop;
    private readonly StackPanel _rows = new() { Margin = new Thickness(14, 8, 14, 8) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Dictionary<string, List<Game>> _byLeague = new();
    private readonly Dictionary<string, BitmapImage> _logos = new();
    private Flight? _flightNow;
    private DateTime _nextFullScan = DateTime.MinValue;
    private bool _busy;
    private Point? _pressAt;

    public LiveActivitiesWindow(IReadOnlyList<string> teams, string flight, Point? position, bool glass, ILogger? log, Action<Point> moved)
    {
        _teams = teams;
        _flight = flight;
        _log = log;
        _moved = moved;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Atoll Live Activities";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (position is { } p) { Left = p.X; Top = p.Y; }

        _panel = new GlassPanel(Color.FromArgb(0x70, 0x1C, 0x1C, 0x1E), Color.FromRgb(0x10, 0x10, 0x12))
        {
            Child = _rows, Width = W, Margin = new Thickness(GlassPanel.BlurPad / 2), Radius = new CornerRadius(22),
            Cursor = Cursors.SizeAll,
        };
        _root.Children.Add(_panel);
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass, () => new[] { _panel }) { IntervalMs = 700 };
        _panel.Glass = _backdrop.Enabled;

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x08000000); // tool window, no activate
            if (position is null)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - W - 40;
                Top = wa.Bottom - 200;
            }
        };
        MouseLeftButtonDown += (_, _) =>
        {
            _pressAt = new Point(Left, Top);
            _backdrop.IntervalMs = 60;
            try { DragMove(); } catch { }
            _backdrop.IntervalMs = 700;
            if (_pressAt is { } a && (Math.Abs(a.X - Left) > 2 || Math.Abs(a.Y - Top) > 2)) _moved(new Point(Left, Top));
            _pressAt = null;
            _backdrop.Refresh();
        };
        _timer.Tick += async (_, _) => await Refresh();
        Closed += (_, _) => { _timer.Stop(); _backdrop.Dispose(); };
    }

    /// <summary>Starts checking; the window shows itself when there's something live.</summary>
    public async void Start()
    {
        _timer.Start();
        await Refresh();
    }

    private async Task Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (_teams.Count > 0) await RefreshScores();
            if (_flight.Length > 0)
            {
                try { _flightNow = await LiveFeeds.FlightAsync(_flight); }
                catch (Exception ex) { _log?.LogDebug($"Live Activities flight: {ex.Message}"); }
            }
            Render();
        }
        finally { _busy = false; }
    }

    private async Task RefreshScores()
    {
        var full = DateTime.UtcNow >= _nextFullScan;
        var leagues = full
            ? LiveFeeds.Leagues
            : LiveFeeds.Leagues.Where(l => _byLeague.TryGetValue(l.Label, out var g) && g.Any(Worth)).ToArray();
        if (full) _nextFullScan = DateTime.UtcNow.AddMinutes(10);

        await Task.WhenAll(leagues.Select(async l =>
        {
            try
            {
                var games = (await LiveFeeds.ScoreboardAsync(l.Path, l.Label)).Where(g => LiveFeeds.Follows(g, _teams)).ToList();
                lock (_byLeague) _byLeague[l.Label] = games;
            }
            catch (Exception ex) { _log?.LogDebug($"Live Activities {l.Label}: {ex.Message}"); }
        }));
    }

    /// <summary>Live now, starting within 12 hours, or finished in the last 4.</summary>
    private static bool Worth(Game g) => g.State switch
    {
        "in" => true,
        "pre" => g.Start - DateTime.UtcNow < TimeSpan.FromHours(12),
        _ => DateTime.UtcNow - g.Start < TimeSpan.FromHours(6.5),
    };

    private void Render()
    {
        List<Game> games;
        lock (_byLeague)
            games = _byLeague.Values.SelectMany(g => g).Where(Worth)
                .OrderBy(g => g.State == "in" ? 0 : g.State == "pre" ? 1 : 2).ThenBy(g => g.Start).Take(3).ToList();

        _rows.Children.Clear();
        foreach (var g in games) AddRow(GameRow(g));
        if (_flightNow is { } f) AddRow(FlightRow(f));

        var any = _rows.Children.Count > 0;
        if (any && !IsVisible) { Show(); _backdrop.Refresh(); }
        else if (!any && IsVisible) Hide();
        _backdrop.IntervalMs = any ? 700 : Timeout;
        // Check live games more often.
        _timer.Interval = TimeSpan.FromSeconds(games.Any(g => g.State == "in") ? 20 : 60);
    }

    private void AddRow(UIElement row)
    {
        if (_rows.Children.Count > 0) _rows.Children.Add(new Border { Height = 1, Background = Divider, Margin = new Thickness(0, 2, 0, 2) });
        _rows.Children.Add(row);
    }

    private UIElement GameRow(Game g)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var w in new[] { 26.0, 0, 76, 0, 26 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });

        void Team(Side s, int col, bool right)
        {
            var logo = Logo(s.Logo);
            Grid.SetColumn(logo, right ? 4 : 0);
            grid.Children.Add(logo);
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(6, 0, 6, 0),
            };
            var abbr = new TextBlock { Text = s.Abbr, Foreground = Muted, FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
            var score = new TextBlock
            {
                Text = g.State == "pre" ? "" : s.Score, Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(right ? 0 : 7, 0, right ? 7 : 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            if (right) { stack.Children.Add(score); stack.Children.Add(abbr); }
            else { stack.Children.Add(abbr); stack.Children.Add(score); }
            Grid.SetColumn(stack, col);
            grid.Children.Add(stack);
        }
        Team(g.Away, 1, right: false);
        Team(g.Home, 3, right: true);

        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var detail = g.State == "pre"
            ? (g.Start.ToLocalTime().Date == DateTime.Today ? "" : g.Start.ToLocalTime().ToString("ddd ", CultureInfo.CurrentCulture))
              + g.Start.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)
            : g.Detail;
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (g.State == "in")
            line.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = LiveRed, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(new TextBlock { Text = detail, Foreground = g.State == "in" ? Brushes.White : Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 70 });
        mid.Children.Add(line);
        mid.Children.Add(new TextBlock { Text = g.League, Foreground = Muted, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 76 });
        Grid.SetColumn(mid, 2);
        grid.Children.Add(mid);
        return grid;
    }

    private FrameworkElement Logo(string? url)
    {
        var img = new Image { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        if (url is not null)
        {
            if (!_logos.TryGetValue(url, out var bmp))
            {
                try
                {
                    bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(url);
                    bmp.DecodePixelWidth = 48;
                    bmp.EndInit();
                    _logos[url] = bmp;
                }
                catch { bmp = null; }
            }
            img.Source = bmp;
        }
        return img;
    }

    private static UIElement FlightRow(Flight f)
    {
        var plane = new TextBlock
        {
            Text = "", FontFamily = Icons, FontSize = 18, Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 12, 0),
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = f.Callsign, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrEmpty(f.Type))
            head.Children.Add(new TextBlock { Text = "  " + f.Type, Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(head);
        text.Children.Add(new TextBlock { Text = LiveFeeds.Describe(f), Foreground = Muted, FontSize = 12 });
        var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
        DockPanel.SetDock(plane, Dock.Left);
        row.Children.Add(plane);
        row.Children.Add(text);
        return row;
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private const int Timeout = System.Threading.Timeout.Infinite;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
}
