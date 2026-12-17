using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>A short-lived closed-notch message: an icon (or colour swatch) on
/// the left wing, one line of text on the right wing.
/// <paramref name="Path"/>: a file a click on the pill reveals in Explorer.</summary>
public sealed record Notice(Geometry? Glyph, Color Tint, string Text, Color? Swatch = null, string? Path = null,
    Action? Click = null);

/// <summary>
/// Closed-notch notice pill, laid out like the inline HUD:
/// [icon] [gap: closed width − 20] [text]. Used for picked colours, finished
/// downloads, network changes and Focus.
/// </summary>
public sealed class ClosedNoticeActivity : UserControl
{
    private const double SideMargin = 10;
    private const double InfoWidth = 30;
    private const double MaxTextWidth = 170;
    private const double FontSize_ = 12.5;

    // SF-Symbol-style glyphs on a 24×24 grid (stroked).
    public static readonly Geometry DownloadGlyph = Frozen(
        "M 12,3.5 V 14 M 7.5,9.8 L 12,14.3 L 16.5,9.8 M 4.5,15.5 V 18.5 C 4.5,19.6 5.4,20.5 6.5,20.5 H 17.5 C 18.6,20.5 19.5,19.6 19.5,18.5 V 15.5");
    public static readonly Geometry WifiGlyph = Frozen(
        "M 2.8,9.6 C 8,4.6 16,4.6 21.2,9.6 M 6,13.1 C 9.4,9.9 14.6,9.9 18,13.1 M 9.2,16.6 C 10.8,15.2 13.2,15.2 14.8,16.6 M 12,20 L 12,20.1");
    public static readonly Geometry WifiOffGlyph = Frozen(
        "M 2.8,9.6 C 8,4.6 16,4.6 21.2,9.6 M 6,13.1 C 9.4,9.9 14.6,9.9 18,13.1 M 9.2,16.6 C 10.8,15.2 13.2,15.2 14.8,16.6 M 12,20 L 12,20.1 M 4,3.5 L 20,20.5");
    public static readonly Geometry EthernetGlyph = Frozen(
        "M 4.5,6.5 H 19.5 V 15.5 H 4.5 Z M 8.5,19.5 H 15.5 M 12,15.5 V 19.5 M 8,10 V 12 M 10.7,10 V 12 M 13.3,10 V 12 M 16,10 V 12");
    public static readonly Geometry LockGlyph = Frozen(
        "M 7.5,11 V 8 C 7.5,5.3 9.5,3.5 12,3.5 C 14.5,3.5 16.5,5.3 16.5,8 V 11 M 5.5,11 H 18.5 V 20.5 H 5.5 Z");
    public static readonly Geometry KeyboardGlyph = Frozen(
        "M 3,6.5 H 21 V 17.5 H 3 Z M 6.5,10 L 6.5,10.1 M 9.8,10 L 9.8,10.1 M 13.1,10 L 13.1,10.1 M 16.5,10 L 16.5,10.1 M 8,14 H 16");
    public static readonly Geometry MoonGlyph = Frozen(
        "M 19.5,14.8 C 15.2,16.4 10.3,14.2 8.7,9.9 C 8,8 8,5.9 8.7,4 C 4.4,5.6 2.2,10.5 3.8,14.8 C 5.4,19.1 10.3,21.3 14.6,19.7 C 16.9,18.8 18.7,17 19.5,14.8 Z");

    public string Text { get; private set; }

    private readonly TextBlock _text;
    private readonly ColumnDefinition _textColumn;

    public static double PillWidth(Notice n, double closedWidth) =>
        SideMargin + InfoWidth + Math.Max(closedWidth - 20, 0) + TextWidth(n.Text) + SideMargin;

    public ClosedNoticeActivity(Notice n)
    {
        Text = n.Text;
        IsHitTestVisible = false;
        var tint = new SolidColorBrush(n.Tint);
        tint.Freeze();

        FrameworkElement icon = n.Swatch is { } sw
            ? new Ellipse
            {
                Width = 14, Height = 14,
                Fill = new SolidColorBrush(sw),
                Stroke = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1,
            }
            : new Path
            {
                Data = n.Glyph,
                Width = 16, Height = 16,
                Stretch = Stretch.Uniform,
                Stroke = tint,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(2, 0, 0, 0);

        var text = _text = new TextBlock
        {
            Text = n.Text,
            FontSize = FontSize_,
            FontWeight = FontWeights.Medium,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = MaxTextWidth,
        };

        var root = new Grid { Margin = new Thickness(SideMargin, 0, SideMargin, 0) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(InfoWidth) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _textColumn = new ColumnDefinition { Width = new GridLength(TextWidth(n.Text)) };
        root.ColumnDefinitions.Add(_textColumn);
        Grid.SetColumn(text, 2);
        root.Children.Add(icon);
        root.Children.Add(text);
        Content = root;
    }

    /// <summary>Updates the text in place (live countdowns, progress).</summary>
    public void SetText(string text)
    {
        if (text == Text) return;
        Text = text;
        _text.Text = text;
        _textColumn.Width = new GridLength(TextWidth(text));
    }

    private static double TextWidth(string s)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
            FontSize_, Brushes.White, 1.0);
        return Math.Min(Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 4, MaxTextWidth);
    }

    private static Geometry Frozen(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}
