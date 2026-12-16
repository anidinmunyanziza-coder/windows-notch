using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// A liquid-glass surface: a blurred, colour-boosted copy of the screen
/// behind it (fed by <see cref="ShortcutDockWindow"/>), a tint, a light sheen
/// and a bright rim. In "black" mode it is a plain notch-black panel.
/// </summary>
public sealed class GlassPanel : Grid
{
    /// <summary>How far the blurred backdrop reaches past the edges, so the
    /// blur doesn't fade out at them.</summary>
    public const double BlurPad = 30;

    private readonly Rectangle _backdrop;
    private readonly ImageBrush _brush = new() { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
    private readonly Border _tint = new();
    private readonly Border _sheen = new();
    private readonly Border _rim = new() { BorderThickness = new Thickness(1) };
    private readonly Border _content = new();
    private CornerRadius _radius;
    private bool _glass = true;
    private readonly Color _glassTint;
    private readonly Color _solid;

    public GlassPanel(Color glassTint, Color solid)
    {
        _glassTint = glassTint;
        _solid = solid;
        _backdrop = new Rectangle
        {
            Margin = new Thickness(-BlurPad),
            Fill = _brush,
            Effect = new BlurEffect { Radius = 22, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
        };
        _sheen.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x55, 255, 255, 255), 0),
                new(Color.FromArgb(0x00, 255, 255, 255), 0.42),
                new(Color.FromArgb(0x00, 255, 255, 255), 0.75),
                new(Color.FromArgb(0x1E, 255, 255, 255), 1),
            }, new Point(0, 0), new Point(1, 1));
        _rim.BorderBrush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0xB0, 255, 255, 255), 0),
                new(Color.FromArgb(0x38, 255, 255, 255), 0.5),
                new(Color.FromArgb(0x70, 255, 255, 255), 1),
            }, new Point(0, 0), new Point(0.3, 1));

        Children.Add(_backdrop);
        Children.Add(_tint);
        Children.Add(_sheen);
        Children.Add(_rim);
        Children.Add(_content);
        SizeChanged += (_, _) => UpdateClip();
        Apply();
    }

    public UIElement? Child
    {
        get => _content.Child;
        set => _content.Child = value;
    }

    public CornerRadius Radius
    {
        get => _radius;
        set
        {
            _radius = value;
            _rim.CornerRadius = value;
            UpdateClip();
        }
    }

    public bool Glass
    {
        get => _glass;
        set
        {
            _glass = value;
            Apply();
        }
    }

    /// <summary>The captured screen and where this panel's (padded) area sits
    /// in it, in the capture's pixels.</summary>
    public void SetBackdrop(ImageSource? image, Rect viewbox)
    {
        if (!_glass) return;
        _brush.ImageSource = image;
        _brush.Viewbox = viewbox;
    }

    private void Apply()
    {
        _backdrop.Visibility = _glass ? Visibility.Visible : Visibility.Collapsed;
        _sheen.Visibility = _glass ? Visibility.Visible : Visibility.Collapsed;
        _rim.Visibility = _glass ? Visibility.Visible : Visibility.Collapsed;
        _tint.Background = new SolidColorBrush(_glass ? _glassTint : _solid);
        if (!_glass) _brush.ImageSource = null;
    }

    private void UpdateClip()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        Clip = Rounded(ActualWidth, ActualHeight, _radius);
    }

    /// <summary>A rectangle with its own radius per corner.</summary>
    public static Geometry Rounded(double w, double h, CornerRadius r)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(r.TopLeft, 0), true, true);
            c.LineTo(new Point(w - r.TopRight, 0), true, false);
            if (r.TopRight > 0) c.ArcTo(new Point(w, r.TopRight), new Size(r.TopRight, r.TopRight), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(w, h - r.BottomRight), true, false);
            if (r.BottomRight > 0) c.ArcTo(new Point(w - r.BottomRight, h), new Size(r.BottomRight, r.BottomRight), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(r.BottomLeft, h), true, false);
            if (r.BottomLeft > 0) c.ArcTo(new Point(0, h - r.BottomLeft), new Size(r.BottomLeft, r.BottomLeft), 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(0, r.TopLeft), true, false);
            if (r.TopLeft > 0) c.ArcTo(new Point(r.TopLeft, 0), new Size(r.TopLeft, r.TopLeft), 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}
