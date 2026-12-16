using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Atoll.Platform.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ILogger = Atoll.Core.Contracts.ILogger;
using Path = System.Windows.Shapes.Path;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Live Text: freezes the monitor under the cursor, lets you drag a box over
/// any text (even in images or videos), reads it with Windows' built-in text
/// recognition and copies it. Esc or a right-click cancels. Nothing leaves the
/// PC.
/// </summary>
public sealed class LiveTextOverlay : Window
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

    private static readonly Geometry TextGlyph = Freeze(Geometry.Parse(
        "M 4,7 V 4.5 H 20 V 7 M 12,4.5 V 19.5 M 9,19.5 H 15"));
    private static readonly Geometry NoneGlyph = Freeze(Geometry.Parse(
        "M 12,3.5 A 8.5,8.5 0 1 1 11.99,3.5 Z M 6,6 L 18,18"));

    private readonly ILogger? _log;
    private readonly BitmapSource _shot;
    private readonly Rect _monitor;           // device pixels
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _box = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)), StrokeThickness = 1.5,
        StrokeDashArray = new DoubleCollection { 4, 3 }, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
    };
    private readonly Border _hint;
    private Point? _start;
    private static bool _running;

    /// <summary>Starts a Live Text selection (ignored if one is on screen).</summary>
    public static void Start(ILogger? log)
    {
        if (_running) return;
        var monitor = HudToast.MonitorUnderCursor();
        var shot = Grab(monitor);
        if (shot is null) { log?.LogWarn("Live Text: couldn't capture the screen"); return; }
        _running = true;
        log?.LogInfo("Live Text: pick an area");
        var w = new LiveTextOverlay(shot, monitor, log);
        w.Closed += (_, _) => { _running = false; log?.LogDebug("Live Text: overlay closed"); };
        w.Show();
        w.Activate();
        WindowFocus.Take(new WindowInteropHelper(w).Handle); // also when started from a hot corner
    }

    private LiveTextOverlay(BitmapSource shot, Rect monitor, ILogger? log)
    {
        _shot = shot;
        _monitor = monitor;
        _log = log;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "Atoll Live Text";
        Background = Brushes.Black;

        var img = new Image { Source = shot, Stretch = Stretch.Fill };
        var grid = new Grid();
        grid.Children.Add(img);
        grid.Children.Add(_canvas);
        _canvas.Children.Add(_dim);
        _canvas.Children.Add(_box);

        _hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x1C, 0x1C, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0.5),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 60, 0, 0), IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "Drag over the text to copy it · Esc to cancel", Foreground = Brushes.White, FontSize = 13,
                FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI"),
            },
        };
        grid.Children.Add(_hint);
        Content = grid;

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            // Cover exactly the monitor that was frozen (device pixels).
            SetWindowPos(h, new IntPtr(-1), (int)_monitor.Left, (int)_monitor.Top, (int)_monitor.Width, (int)_monitor.Height, 0x0040);
        };
        _canvas.SizeChanged += (_, _) => { if (_start is null) UpdateDim(null); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseRightButtonUp += (_, _) => Close();
        Deactivated += (_, _) => { if (IsVisible && _start is null) Close(); };
        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(_canvas);
            _canvas.CaptureMouse();
            _box.Visibility = Visibility.Visible;
            _hint.Visibility = Visibility.Collapsed;
            Update(_start.Value);
        };
        _canvas.MouseMove += (_, e) => { if (_start is not null) Update(e.GetPosition(_canvas)); };
        _canvas.MouseLeftButtonUp += async (_, e) =>
        {
            if (_start is not { } a) return;
            _canvas.ReleaseMouseCapture();
            var b = e.GetPosition(_canvas);
            _start = null;
            var sel = new Rect(a, b);
            Close();
            if (sel.Width < 6 || sel.Height < 6) return;
            await Recognize(sel);
        };
    }

    private void Update(Point p)
    {
        var r = new Rect(_start!.Value, p);
        Canvas.SetLeft(_box, r.X);
        Canvas.SetTop(_box, r.Y);
        _box.Width = r.Width;
        _box.Height = r.Height;
        UpdateDim(r);
    }

    /// <summary>Dims everything except the selection.</summary>
    private void UpdateDim(Rect? hole)
    {
        var all = new RectangleGeometry(new Rect(0, 0, _canvas.ActualWidth, _canvas.ActualHeight));
        _dim.Data = hole is { } h
            ? new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(h))
            : all;
    }

    private async Task Recognize(Rect sel)
    {
        // Selection in DIPs → pixels of the frozen shot.
        var sx = _shot.PixelWidth / _canvas.ActualWidth;
        var sy = _shot.PixelHeight / _canvas.ActualHeight;
        var px = new Int32Rect(
            (int)Math.Max(0, sel.X * sx), (int)Math.Max(0, sel.Y * sy),
            (int)Math.Min(_shot.PixelWidth - sel.X * sx, sel.Width * sx), (int)Math.Min(_shot.PixelHeight - sel.Y * sy, sel.Height * sy));
        if (px.Width <= 0 || px.Height <= 0) return;

        string text;
        try { text = await ReadText(new CroppedBitmap(_shot, px)); }
        catch (Exception ex)
        {
            _log?.LogWarn($"Live Text failed: {ex.Message}");
            HudToast.Shared.Show("Couldn't read text", ex.Message, NoneGlyph, Color.FromRgb(0xFF, 0x6B, 0x60));
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            HudToast.Shared.Show("No text found", "Try a larger box around the words", NoneGlyph, Color.FromRgb(0xAE, 0xAE, 0xB2));
            return;
        }
        try { Clipboard.SetText(text); } catch { /* clipboard busy */ }
        var flat = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Trim();
        _log?.LogInfo($"Live Text: copied {text.Length} characters");
        HudToast.Shared.Show("Text copied", flat.Length > 48 ? flat[..48] + "…" : flat, TextGlyph, Color.FromRgb(0x64, 0xD2, 0xFF), seconds: 2.6);
    }

    /// <summary>Runs Windows OCR on <paramref name="bmp"/>, one line per text line.</summary>
    public static async Task<string> ReadText(BitmapSource bmp)
    {
        var engine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException("No text recognition language is installed");

        // Small crops read better a bit bigger.
        BitmapSource src = bmp;
        var scale = Math.Clamp(1000.0 / Math.Max(bmp.PixelWidth, bmp.PixelHeight), 1, 3);
        if (scale > 1.2) src = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
        if (Math.Max(src.PixelWidth, src.PixelHeight) > global::Windows.Media.Ocr.OcrEngine.MaxImageDimension)
            src = new TransformedBitmap(bmp, new ScaleTransform(
                global::Windows.Media.Ocr.OcrEngine.MaxImageDimension / (double)Math.Max(bmp.PixelWidth, bmp.PixelHeight) * 0.98,
                global::Windows.Media.Ocr.OcrEngine.MaxImageDimension / (double)Math.Max(bmp.PixelWidth, bmp.PixelHeight) * 0.98));

        using var ms = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        enc.Save(ms);
        ms.Position = 0;

        using var ras = ms.AsRandomAccessStream();
        var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
        using var soft = await decoder.GetSoftwareBitmapAsync(
            global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(soft);
        return string.Join("\n", result.Lines.Select(l => l.Text)).Trim();
    }

    private static BitmapSource? Grab(Rect m)
    {
        int x = (int)m.Left, y = (int)m.Top, w = (int)m.Width, h = (int)m.Height;
        var sdc = GetDC(IntPtr.Zero);
        var mdc = CreateCompatibleDC(sdc);
        var bmp = CreateCompatibleBitmap(sdc, w, h);
        var old = SelectObject(mdc, bmp);
        try
        {
            var ok = BitBlt(mdc, 0, 0, w, h, sdc, x, y, 0x00CC0020 | 0x40000000); // SRCCOPY | CAPTUREBLT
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

    private static Geometry Freeze(Geometry g) { g.Freeze(); return g; }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
