using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;
using Path = System.Windows.Shapes.Path;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// A liquid-glass desktop widget: the weather where you are and a row of
/// world clocks. Sits on the desktop under your windows; drag it anywhere.
/// </summary>
public sealed class WeatherWidget : Window
{
    private const double W = 300;
    private static readonly Brush Muted = Frozen(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Faint = Frozen(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly FontFamily Font = new("SF Pro Display, Segoe UI Variable Display, Segoe UI");

    private readonly string _city;
    private readonly bool _fahrenheit;
    private readonly IReadOnlyList<string> _clockCities;
    private readonly ILogger? _log;
    private readonly Action<Point> _moved;

    private readonly Grid _root = new();
    private readonly GlassPanel _panel;
    private readonly GlassBackdrop _backdrop;
    private readonly StackPanel _weather = new();
    private readonly StackPanel _clocks = new() { Orientation = Orientation.Horizontal };
    private readonly DispatcherTimer _weatherTimer = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly List<(TextBlock time, TextBlock day, string zone)> _clockViews = new();
    private Point? _pressAt;

    public WeatherWidget(string city, bool fahrenheit, IReadOnlyList<string> clockCities, Point? position,
        bool glass, ILogger? log, Action<Point> moved)
    {
        _city = city;
        _fahrenheit = fahrenheit;
        _clockCities = clockCities;
        _log = log;
        _moved = moved;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Atoll weather";
        FontFamily = Font;

        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 16), Width = W - 36 };
        body.Children.Add(_weather);
        body.Children.Add(new Border { Height = 1, Background = Faint, Margin = new Thickness(0, 12, 0, 10) });
        body.Children.Add(_clocks);

        _panel = new GlassPanel(Color.FromArgb(0x5C, 0x1C, 0x1C, 0x1E), Color.FromRgb(0x1C, 0x1C, 0x1E))
        {
            Child = body, Margin = new Thickness(GlassPanel.BlurPad / 2), Radius = new CornerRadius(24),
            Cursor = Cursors.SizeAll,
        };
        _root.Children.Add(_panel);
        Content = _root;
        _backdrop = new GlassBackdrop(this, _root, glass, () => new[] { _panel }) { IntervalMs = 1500 };
        _panel.Glass = _backdrop.Enabled;

        if (position is { } p) { WindowStartupLocation = WindowStartupLocation.Manual; Left = p.X; Top = p.Y; }
        else WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80 | 0x08000000); // tool window, no activate
            // Owned by the desktop, so Show desktop (Win+D) leaves it in place.
            var desktop = FindWindow("Progman", null);
            if (desktop != IntPtr.Zero) SetWindowLongPtr(h, -8, desktop);
            if (position is null)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - W - 40;
                Top = wa.Top + 60;
            }
            ClampToScreen();
            SendToBack(h);
        };
        Loaded += async (_, _) => await RefreshWeather();

        // Drag anywhere; a plain click just refreshes.
        MouseLeftButtonDown += (_, e) =>
        {
            _pressAt = new Point(Left, Top);
            try { DragMove(); } catch { /* released early */ }
            if (_pressAt is { } a && (Math.Abs(a.X - Left) > 2 || Math.Abs(a.Y - Top) > 2))
            {
                ClampToScreen();
                _moved(new Point(Left, Top));
            }
            _backdrop.Refresh();
            _pressAt = null;
        };
        LocationChanged += (_, _) => { if (_pressAt is not null) _backdrop.IntervalMs = 60; };
        MouseLeftButtonUp += (_, _) => _backdrop.IntervalMs = 1500;
        Activated += (_, _) => SendToBack(new WindowInteropHelper(this).Handle);

        BuildClocks();
        _clockTimer.Tick += (_, _) => UpdateClocks();
        _clockTimer.Start();
        _weatherTimer.Tick += async (_, _) => await RefreshWeather();
        _weatherTimer.Start();
        Closed += (_, _) => { _clockTimer.Stop(); _weatherTimer.Stop(); _backdrop.Dispose(); };
    }

    // ------------------------------------------------------------------
    // Weather
    // ------------------------------------------------------------------

    private async Task RefreshWeather()
    {
        if (string.IsNullOrWhiteSpace(_city))
        {
            ShowMessage("Weather", "Type your city in Settings → Widgets.");
            return;
        }
        try
        {
            var place = await Weather.FindAsync(_city);
            if (place is null) { ShowMessage(_city, "Couldn't find this city. Check the spelling in Settings."); return; }
            ShowWeather(await Weather.CurrentAsync(place, _fahrenheit));
        }
        catch (Exception ex)
        {
            _log?.LogWarn($"Weather: {ex.Message}");
            if (_weather.Children.Count == 0 || _weather.Tag is not WeatherNow) ShowMessage(_city, "No connection. Trying again soon.");
            _weatherTimer.Interval = TimeSpan.FromMinutes(2);
            return;
        }
        _weatherTimer.Interval = TimeSpan.FromMinutes(15);
    }

    private void ShowMessage(string title, string text)
    {
        _weather.Tag = null;
        _weather.Children.Clear();
        _weather.Children.Add(Text(title, 15, FontWeights.SemiBold, Brushes.White));
        _weather.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
    }

    private void ShowWeather(WeatherNow w)
    {
        _weather.Tag = w;
        _weather.Children.Clear();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        left.Children.Add(Text(w.Place.Name, 15, FontWeights.SemiBold, Brushes.White));
        left.Children.Add(Text(Deg(w.Temp), 44, FontWeights.Light, Brushes.White, new Thickness(0, -4, 0, -4)));
        top.Children.Add(left);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        var big = Icon(Weather.Kind(w.Code, w.IsDay), 30);
        big.HorizontalAlignment = HorizontalAlignment.Right;
        big.Margin = new Thickness(0, 0, 0, 6);
        right.Children.Add(big);
        right.Children.Add(Text(Weather.Describe(w.Code), 12.5, FontWeights.Medium, Brushes.White, align: TextAlignment.Right));
        right.Children.Add(Text($"H:{Deg(w.High)}  L:{Deg(w.Low)}", 12, FontWeights.Normal, Muted, align: TextAlignment.Right));
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        _weather.Children.Add(top);

        if (w.Next.Count > 0)
        {
            var hours = new UniformGrid { Rows = 1, Columns = w.Next.Count, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var h in w.Next)
            {
                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                col.Children.Add(Text(h.Time.ToString("h tt", CultureInfo.CurrentCulture).ToLowerInvariant().Replace(" ", ""), 11, FontWeights.Normal, Muted, align: TextAlignment.Center));
                var ic = Icon(Weather.Kind(h.Code, h.Time.Hour is >= 6 and < 20), 16);
                ic.Margin = new Thickness(0, 5, 0, 5);
                col.Children.Add(ic);
                col.Children.Add(Text(Deg(h.Temp), 12.5, FontWeights.Medium, Brushes.White, align: TextAlignment.Center));
                hours.Children.Add(col);
            }
            _weather.Children.Add(hours);
        }
    }

    private static string Deg(double t) => $"{Math.Round(t):0}°";

    // ------------------------------------------------------------------
    // World clocks
    // ------------------------------------------------------------------

    private async void BuildClocks()
    {
        _clocks.Children.Clear();
        _clockViews.Clear();
        AddClock("Local", TimeZoneInfo.Local.Id);
        foreach (var name in _clockCities.Take(3))
        {
            try
            {
                if (await Weather.FindAsync(name) is { } p) AddClock(p.Name, p.TimeZone);
            }
            catch (Exception ex) { _log?.LogWarn($"Clock {name}: {ex.Message}"); }
        }
        UpdateClocks();
    }

    private void AddClock(string label, string zone)
    {
        var col = new StackPanel { Width = (W - 36) / 4 };
        col.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis });
        var time = Text("", 15, FontWeights.Medium, Brushes.White);
        var day = Text("", 10.5, FontWeights.Normal, Muted);
        col.Children.Add(time);
        col.Children.Add(day);
        _clocks.Children.Add(col);
        _clockViews.Add((time, day, zone));
    }

    private void UpdateClocks()
    {
        var local = DateTime.Now;
        foreach (var (time, day, zone) in _clockViews)
        {
            var t = zone == TimeZoneInfo.Local.Id ? local : Weather.TimeIn(zone);
            time.Text = t.ToString("t", CultureInfo.CurrentCulture);
            var diff = (int)Math.Round((t - local).TotalHours);
            day.Text = zone == TimeZoneInfo.Local.Id ? t.ToString("ddd", CultureInfo.CurrentCulture)
                : (t.Date != local.Date ? (t.Date > local.Date ? "Tomorrow" : "Yesterday") : "Today") + $", {(diff >= 0 ? "+" : "")}{diff}h";
        }
    }

    // ------------------------------------------------------------------
    // Drawing helpers
    // ------------------------------------------------------------------

    private static TextBlock Text(string s, double size, FontWeight weight, Brush fg, Thickness? margin = null,
        TextAlignment align = TextAlignment.Left) =>
        new() { Text = s, FontSize = size, FontWeight = weight, Foreground = fg, Margin = margin ?? default, TextAlignment = align };

    private static readonly Color Sun = Color.FromRgb(0xFF, 0xD6, 0x0A);
    private static readonly Color Cloud = Color.FromRgb(0xE5, 0xE5, 0xEA);
    private static readonly Color Rain = Color.FromRgb(0x64, 0xD2, 0xFF);

    /// <summary>A small line-art sky icon.</summary>
    public static FrameworkElement Icon(string kind, double size)
    {
        var g = new Grid { Width = size, Height = size };
        void Add(string data, Color c, bool fill = false)
        {
            var p = new Path
            {
                Data = Geometry.Parse(data), Stretch = Stretch.None, StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Stroke = new SolidColorBrush(c), Fill = fill ? new SolidColorBrush(c) : null,
            };
            g.Children.Add(new Viewbox { Child = new Canvas { Width = 24, Height = 24, Children = { p } } });
        }
        const string cloud = "M 7,18 H 17.5 A 3.6,3.6 0 0 0 17.2,10.8 A 5.2,5.2 0 0 0 7.2,11.6 A 3.2,3.2 0 0 0 7,18 Z";
        switch (kind)
        {
            case "sun":
                Add("M 12,8 A 4,4 0 1 1 11.99,8 Z", Sun, fill: true);
                Add("M 12,2.5 V 4.5 M 12,19.5 V 21.5 M 2.5,12 H 4.5 M 19.5,12 H 21.5 M 5.3,5.3 L 6.7,6.7 M 17.3,17.3 L 18.7,18.7 M 5.3,18.7 L 6.7,17.3 M 17.3,6.7 L 18.7,5.3", Sun);
                break;
            case "moon":
                Add("M 15.5,3.5 A 8.5,8.5 0 1 0 20.5,15.5 A 7,7 0 0 1 15.5,3.5 Z", Color.FromRgb(0xF2, 0xF2, 0xF7), fill: true);
                break;
            case "partly":
                Add("M 9,4.5 A 3.6,3.6 0 1 1 8.99,4.5 Z", Sun, fill: true);
                Add("M 9,1.5 V 2.5 M 3.2,8 H 2.2 M 4.8,3.8 L 4.1,3.1 M 13.2,3.8 L 13.9,3.1", Sun);
                Add(cloud, Cloud, fill: true);
                break;
            case "rain":
                Add("M 7,15 H 17.5 A 3.6,3.6 0 0 0 17.2,7.8 A 5.2,5.2 0 0 0 7.2,8.6 A 3.2,3.2 0 0 0 7,15 Z", Cloud, fill: true);
                Add("M 8.5,18 L 7.5,21 M 12.5,18 L 11.5,21 M 16.5,18 L 15.5,21", Rain);
                break;
            case "snow":
                Add("M 7,15 H 17.5 A 3.6,3.6 0 0 0 17.2,7.8 A 5.2,5.2 0 0 0 7.2,8.6 A 3.2,3.2 0 0 0 7,15 Z", Cloud, fill: true);
                Add("M 8,19 h 0.01 M 12,20.5 h 0.01 M 16,19 h 0.01 M 10,22 h 0.01 M 14,22 h 0.01", Color.FromRgb(0xFF, 0xFF, 0xFF));
                break;
            case "storm":
                Add("M 7,15 H 17.5 A 3.6,3.6 0 0 0 17.2,7.8 A 5.2,5.2 0 0 0 7.2,8.6 A 3.2,3.2 0 0 0 7,15 Z", Color.FromRgb(0xAE, 0xAE, 0xB2), fill: true);
                Add("M 12.5,15 L 10.5,18.5 H 13.5 L 11.5,22", Sun);
                break;
            case "fog":
                Add("M 4,9 H 20 M 3,13 H 21 M 5,17 H 19", Cloud);
                break;
            default:
                Add(cloud, Cloud, fill: true);
                break;
        }
        return g;
    }

    private void ClampToScreen()
    {
        var wa = SystemParameters.VirtualScreenWidth > 0
            ? new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
            : SystemParameters.WorkArea;
        var w = ActualWidth > 0 ? ActualWidth : W;
        var h = ActualHeight > 0 ? ActualHeight : 200;
        Left = Math.Clamp(Left, wa.Left - 10, wa.Right - w + 10);
        Top = Math.Clamp(Top, wa.Top - 10, wa.Bottom - h + 10);
    }

    private static void SendToBack(IntPtr h) =>
        SetWindowPos(h, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM, no size/move/activate

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
