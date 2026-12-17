using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Atoll.Platform.Windows.Interop;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>Notch drop cards for the sound output switcher and the update
/// restart warning.</summary>
public static class SystemCards
{
    private static readonly Geometry SpeakerGlyph = Geometry.Parse(
        "M 4,9.5 H 7.5 L 12,5.5 V 18.5 L 7.5,14.5 H 4 Z M 15.5,9 C 16.8,10.6 16.8,13.4 15.5,15 M 18.3,6.5 C 21,9.7 21,14.3 18.3,17.5");
    private static readonly Geometry HeadphonesGlyph = Geometry.Parse(
        "M 4,15 V 12 A 8,8 0 0 1 20,12 V 15 M 4,14 H 7.5 V 20 H 5.5 C 4.7,20 4,19.3 4,18.5 Z M 20,14 H 16.5 V 20 H 18.5 C 19.3,20 20,19.3 20,18.5 Z");
    private static readonly Geometry DisplayGlyph = Geometry.Parse(
        "M 3.5,5 H 20.5 V 16 H 3.5 Z M 9,20 H 15 M 12,16 V 20");
    private static readonly Geometry RestartGlyph = Geometry.Parse(
        "M 19.5,12 A 7.5,7.5 0 1 1 17.3,6.7 M 17.6,3.2 V 7 H 13.8");
    private static readonly Geometry CheckGlyph = Geometry.Parse("M 5,12.5 L 10,17.5 L 19,7");

    private static readonly Brush RowHover = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly Brush RowOn = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Blue = Frozen(Color.FromRgb(0x0A, 0x84, 0xFF));
    private static readonly Brush Orange = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));

    public static Geometry GlyphFor(AudioKind kind) => kind switch
    {
        AudioKind.Headphones => HeadphonesGlyph,
        AudioKind.Display => DisplayGlyph,
        _ => SpeakerGlyph,
    };

    /// <summary>The sound outputs, the default one ticked. Clicking a row
    /// makes it the default.</summary>
    public static FrameworkElement AudioOutputs(IReadOnlyList<AudioOutput> outputs, Action<AudioOutput> pick)
    {
        var list = new StackPanel { Margin = new Thickness(10, 10, 10, 10) };
        list.Children.Add(new TextBlock
        {
            Text = "Sound output", Foreground = DropCards.Muted, FontSize = 11.5, Margin = new Thickness(8, 0, 0, 5),
        });
        if (outputs.Count == 0)
            list.Children.Add(new TextBlock
            {
                Text = "No sound outputs found", Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(8, 2, 0, 4),
            });
        foreach (var o in outputs)
        {
            var row = new DockPanel { Margin = new Thickness(8, 6, 8, 6), LastChildFill = true };
            var icon = Icon(GlyphFor(AudioSwitcher.KindOf(o.Name)), o.IsDefault ? Blue : Brushes.White, 18);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            if (o.IsDefault)
            {
                var check = Icon(CheckGlyph, Blue, 14);
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
            }
            row.Children.Add(new TextBlock
            {
                Text = o.Name, Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(10, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            var b = new Border
            {
                Child = row, CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand,
                Background = o.IsDefault ? RowOn : Brushes.Transparent,
            };
            if (!o.IsDefault)
            {
                b.MouseEnter += (_, _) => b.Background = RowHover;
                b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            }
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(o); };
            list.Children.Add(b);
        }
        list.Children.Add(new TextBlock
        {
            Text = "Ctrl+Alt+A again to switch to the next one", Foreground = DropCards.Muted, FontSize = 11,
            Margin = new Thickness(8, 6, 0, 0),
        });
        return list;
    }

    /// <summary>Windows wants to restart to finish an update. Restart now
    /// asks for a second click.</summary>
    public static FrameworkElement Restart(DateTime? scheduledFor, Action tonight, Action now, Action cancel,
        Action settings, Action dismiss)
    {
        var icon = Icon(RestartGlyph, Orange, 30);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);

        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        text.Children.Add(DropCards.Title(scheduledFor is null ? "Windows needs to restart" : "Restart scheduled"));
        var sub = DropCards.Sub(scheduledFor is { } at
            ? $"Your PC restarts at {at:t}{(at.Date > DateTime.Today ? " tonight" : "")} to finish updates. Save your work before then."
            : "An update is ready. Pick a time so Windows doesn't restart while you're working.");
        sub.TextWrapping = TextWrapping.Wrap;
        sub.TextTrimming = TextTrimming.None;
        text.Children.Add(sub);

        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (scheduledFor is null)
        {
            chips.Children.Add(DropCards.Chip("Restart tonight", tonight, "Restarts at 3:00 AM"));
            Border? nowChip = null;
            var armed = false;
            nowChip = DropCards.Chip("Restart now", () =>
            {
                if (!armed)
                {
                    armed = true;
                    ((TextBlock)nowChip!.Child).Text = "Click again to restart";
                    return;
                }
                now();
            }, "Apps with unsaved work can still stop it");
            chips.Children.Add(nowChip);
            chips.Children.Add(DropCards.Chip("Pause updates", settings, "Opens Windows Update settings"));
        }
        else
        {
            chips.Children.Add(DropCards.Chip("Cancel restart", cancel));
        }
        chips.Children.Add(DropCards.Chip("Later", dismiss));
        text.Children.Add(chips);

        var row = new DockPanel { Margin = new Thickness(18, 14, 16, 14) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        return row;
    }

    private static FrameworkElement Icon(Geometry g, Brush stroke, double size) => new Path
    {
        Data = g, Stroke = stroke, StrokeThickness = 1.7, Width = size, Height = size, Stretch = Stretch.Uniform,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
