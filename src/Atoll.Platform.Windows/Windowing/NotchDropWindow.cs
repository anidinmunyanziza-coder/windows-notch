using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Atoll.Core.Design;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// A black card that grows out of the notch, shows something (a screenshot,
/// a file preview, a notification) and pulls back in. On a top notch the card
/// is the notch itself stretching: it starts as the exact pill outline, tucked
/// just under the notch window (so the pill's own content stays on top), and
/// springs wider and taller with the notch's corner curves and spring. On a
/// side notch it slides out beside it.
/// One card at a time: showing a new one replaces the current one.
/// </summary>
public sealed class NotchDropWindow : Window
{
    private const double CardRadius = 22;
    private const double Margin_ = 24;   // room around the card inside the window
    private const double Gap = 4;        // between the pill's bottom and the card's content
    // The notch's own outline: concave top shoulders, round bottom corners.
    private const double ShoulderR = 6;
    private const double BottomR = 34;
    // The notch's spring (response 0.42 s open / 0.45 s close, no bounce).
    private static readonly (double K, double D) OpenSpring = Spring(0.42), CloseSpring = Spring(0.45);
    private static (double, double) Spring(double response) =>
        (Math.Pow(2 * Math.PI / response, 2), 4 * Math.PI / response);

    private static NotchDropWindow? _shared;
    public static NotchDropWindow Shared => _shared ??= new NotchDropWindow();

    private readonly Canvas _root = new();
    private readonly Path _shape = new() { Fill = Brushes.Black };
    private readonly Border _content = new() { ClipToBounds = true, CacheMode = new BitmapCache() };
    private readonly RectangleGeometry _clip = new() { RadiusX = CardRadius, RadiusY = CardRadius };
    private readonly DispatcherTimer _autoClose = new();
    private IntPtr _hwnd;

    private NotchAnchor? _anchor;
    private Rect _notch;                 // window-local DIPs
    private double _cardW, _cardH;
    private double _p, _v, _target;      // spring: 0 = inside the notch, 1 = out
    private TimeSpan _last;
    private bool _rendering;
    private Action? _onClosed;
    private Func<NotchAnchor?>? _track;
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>The key of the card on screen (null when hidden).</summary>
    public string? CurrentKey { get; private set; }

    private NotchDropWindow()
    {
        // Not a layered window (AllowsTransparency): those are copied back from
        // the GPU every frame and animate at ~30 fps. Instead DWM composites a
        // transparent, frame-less client area on the GPU.
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Title = "Atoll drop";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;

        _root.Children.Add(_shape);
        _root.Children.Add(_content);
        _content.Clip = _clip;
        Content = _root;

        _autoClose.Tick += (_, _) =>
        {
            if (IsMouseOver) return; // keep it while the pointer rests on it
            Dismiss();
        };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(_hwnd, -20, GetWindowLong(_hwnd, -20) | 0x80 | 0x08000000); // tool window, no activate
            var src = HwndSource.FromHwnd(_hwnd);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var m = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(_hwnd, ref m);
            int square = 1, none = unchecked((int)0xFFFFFFFE), off = 1;
            DwmSetWindowAttribute(_hwnd, 33, ref square, 4); // DWMWA_WINDOW_CORNER_PREFERENCE: don't round
            DwmSetWindowAttribute(_hwnd, 34, ref none, 4);   // DWMWA_BORDER_COLOR: none
            DwmSetWindowAttribute(_hwnd, 2, ref off, 4);     // DWMWA_NCRENDERING_POLICY: disabled (no shadow)
        };
        MouseLeave += (_, _) => { if (_autoClose.IsEnabled) { _autoClose.Stop(); _autoClose.Start(); } };
        // Stay attached when the notch changes size or moves.
        _follow.Tick += (_, _) =>
        {
            if (_track?.Invoke() is not { } a || _anchor is null) return;
            if (Math.Abs(a.Notch.X - _anchor.Notch.X) < 1 && Math.Abs(a.Notch.Width - _anchor.Notch.Width) < 1
                && Math.Abs(a.Notch.Bottom - _anchor.Notch.Bottom) < 1 && a.Dock == _anchor.Dock) return;
            _anchor = a;
            Layout(a);
            PlaceWindow();
            Draw();
        };
    }

    /// <summary>Shows <paramref name="content"/> in a card <paramref name="width"/>
    /// wide (height from the content) under the given notch.</summary>
    public void Present(NotchAnchor anchor, string key, FrameworkElement content, double width,
        TimeSpan? autoClose = null, Action? onClosed = null, Func<NotchAnchor?>? track = null)
    {
        _track = track;
        if (track is null) _follow.Stop(); else _follow.Start();
        var replacing = CurrentKey is not null;
        _onClosed?.Invoke();
        _onClosed = onClosed;
        CurrentKey = key;
        _anchor = anchor;

        content.Measure(new Size(width, double.PositiveInfinity));
        _cardW = width;
        _cardH = Math.Ceiling(content.DesiredSize.Height);
        _content.Child = content;
        _content.Width = _cardW;
        _content.Height = _cardH;

        Layout(anchor);
        if (!replacing) { _p = 0; _v = 0; }
        _target = 1;
        if (!IsVisible) Show();
        PlaceWindow();
        StartRendering();

        _autoClose.Stop();
        if (autoClose is { } t)
        {
            _autoClose.Interval = t;
            _autoClose.Start();
        }
    }

    /// <summary>Pulls the card back into the notch.</summary>
    public void Dismiss(string? key = null)
    {
        if (CurrentKey is null || (key is not null && key != CurrentKey)) return;
        _autoClose.Stop();
        _target = 0;
        StartRendering();
    }

    private void Layout(NotchAnchor n)
    {
        var sx = n.ScaleX; var sy = n.ScaleY;
        var notch = new Rect(n.Notch.X / sx, n.Notch.Y / sy, n.Notch.Width / sx, n.Notch.Height / sy);
        var work = new Rect(n.WorkArea.X / sx, n.WorkArea.Y / sy, n.WorkArea.Width / sx, n.WorkArea.Height / sy);

        double w, h, left, top;
        if (n.Dock == NotchDock.Top)
        {
            w = Math.Max(_cardW + 2 * ShoulderR + 12, notch.Width) + 2 * Margin_;
            h = notch.Height + Gap + _cardH + Margin_;
            left = Math.Clamp(notch.Left + notch.Width / 2 - w / 2, work.Left, work.Right - w);
            top = notch.Top;
        }
        else
        {
            w = _cardW + 2 * Margin_;
            h = _cardH + 2 * Margin_;
            left = n.Dock == NotchDock.Left ? notch.Right : notch.Left - w;
            top = Math.Clamp(notch.Top + notch.Height / 2 - h / 2, work.Top, work.Bottom - h);
        }
        _notch = new Rect(notch.Left - left, notch.Top - top, notch.Width, notch.Height);
        Left = left; Top = top; Width = w; Height = h;
        _winRect = new Rect(left, top, w, h);
    }

    private Rect _winRect;

    private void PlaceWindow()
    {
        if (_hwnd == IntPtr.Zero || _anchor is null) return;
        // Cut the window to the card's full size, so clicks on the empty
        // margin reach whatever is below (this isn't a layered window).
        var sx = _anchor.ScaleX; var sy = _anchor.ScaleY;
        Rect card;
        if (_anchor.Dock == NotchDock.Top)
        {
            var w = Math.Max(_cardW + 2 * ShoulderR + 12, _notch.Width);
            card = new Rect(_notch.Left + _notch.Width / 2 - w / 2, _notch.Top, w, _notch.Height + Gap + _cardH + 10);
        }
        else card = new Rect(_anchor.Dock == NotchDock.Left ? Margin_ * 0.5 : _winRect.Width - Margin_ * 0.5 - _cardW,
            (_winRect.Height - _cardH) / 2, _cardW, _cardH);
        SetWindowRgn(_hwnd, CreateRectRgn((int)Math.Floor(card.Left * sx), (int)Math.Floor(card.Top * sy),
            (int)Math.Ceiling(card.Right * sx), (int)Math.Ceiling(card.Bottom * sy)), true);
        // Just under the notch window, so the pill draws over the card's top.
        SetWindowPos(_hwnd, _anchor.Window != IntPtr.Zero ? _anchor.Window : new IntPtr(-1),
            (int)Math.Round(_winRect.X * _anchor.ScaleX), (int)Math.Round(_winRect.Y * _anchor.ScaleY),
            (int)Math.Round(_winRect.Width * _anchor.ScaleX), (int)Math.Round(_winRect.Height * _anchor.ScaleY), 0x10);
    }

    // ── animation ──────────────────────────────────────────────────────

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Min((now - _last).TotalSeconds, 1 / 30.0);
        _last = now;
        if (dt <= 0) return;

        var (k, d) = _target > 0 ? OpenSpring : CloseSpring;
        _v += (k * (_target - _p) - d * _v) * dt;
        _p += _v * dt;
        Draw();

        if (Math.Abs(_target - _p) < 0.002 && Math.Abs(_v) < 0.01)
        {
            _p = _target;
            Draw();
            CompositionTarget.Rendering -= OnFrame;
            _rendering = false;
            if (_target == 0) Finish();
        }
    }

    private void Finish()
    {
        _follow.Stop();
        Hide();
        _content.Child = null;
        CurrentKey = null;
        var done = _onClosed;
        _onClosed = null;
        done?.Invoke();
    }

    private void Draw()
    {
        var p = Math.Max(0, _p);
        var grow = Math.Min(1, p);
        if (_anchor?.Dock == NotchDock.Top) DrawTop(p, grow);
        else DrawSide(p, grow);
        _content.Opacity = Math.Clamp((p - 0.55) / 0.35, 0, 1);
    }

    private void DrawTop(double p, double grow)
    {
        // From the pill's outline (p = 0) to the card (p = 1).
        var cx = _notch.Left + _notch.Width / 2;
        var w = _notch.Width + (Math.Max(_cardW + 2 * ShoulderR + 12, _notch.Width) - _notch.Width) * grow;
        var h = _notch.Height + (Gap + _cardH + 10) * p;
        var startBottom = _notch.Height > 60 ? BottomR : DesignTokens.ClosedCornerRadiusBottom;
        var startTop = _notch.Height > 60 ? DesignTokens.OpenCornerRadiusTop : DesignTokens.ClosedCornerRadiusTop;
        var topR = startTop + (ShoulderR - startTop) * grow;
        var botR = startBottom + (BottomR - startBottom) * grow;
        _shape.Data = NotchOutline(w, h, topR, botR);
        Canvas.SetLeft(_shape, cx - w / 2);
        Canvas.SetTop(_shape, _notch.Top);

        var y1 = _notch.Bottom + Gap;
        Canvas.SetLeft(_content, cx - _cardW / 2);
        Canvas.SetTop(_content, y1);
        _clip.Rect = new Rect(0, 0, _cardW, Math.Max(0, _notch.Top + h - 10 - y1));
    }

    /// <summary>The notch outline (same as the notch window's): flat top with
    /// concave shoulders, straight sides, round bottom corners.</summary>
    private static Geometry NotchOutline(double w, double h, double topR, double botR)
    {
        topR = Math.Max(0, Math.Min(topR, w / 2));
        botR = Math.Max(0, Math.Min(botR, Math.Min((w - 2 * topR) / 2, h - topR)));
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, 0), true, true);
            c.QuadraticBezierTo(new Point(topR, 0), new Point(topR, topR), true, false);
            c.LineTo(new Point(topR, h - botR), true, false);
            c.QuadraticBezierTo(new Point(topR, h), new Point(topR + botR, h), true, false);
            c.LineTo(new Point(w - topR - botR, h), true, false);
            c.QuadraticBezierTo(new Point(w - topR, h), new Point(w - topR, h - botR), true, false);
            c.LineTo(new Point(w - topR, topR), true, false);
            c.QuadraticBezierTo(new Point(w - topR, 0), new Point(w, 0), true, false);
        }
        g.Freeze();
        return g;
    }

    private void DrawSide(double p, double grow)
    {
        var left = _anchor!.Dock == NotchDock.Left;
        var w = _cardW * (0.6 + 0.4 * grow);
        var h = _cardH * (0.6 + 0.4 * grow);
        var x = left ? Margin_ * 0.5 - (1 - grow) * 30 : Width - Margin_ * 0.5 - w + (1 - grow) * 30;
        var y = (Height - h) / 2;
        _shape.Data = new RectangleGeometry(new Rect(x, y, w, h), CardRadius, CardRadius);
        _shape.Opacity = Math.Clamp(p * 2, 0, 1);
        Canvas.SetLeft(_content, x + (w - _cardW) / 2);
        Canvas.SetTop(_content, y + (h - _cardH) / 2);
        Canvas.SetLeft(_shape, 0);
        Canvas.SetTop(_shape, 0);
        _clip.Rect = new Rect(0, 0, _cardW, _cardH);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

