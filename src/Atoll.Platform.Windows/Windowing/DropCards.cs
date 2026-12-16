using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>Contents for <see cref="NotchDropWindow"/> cards: the screenshot
/// thumbnail and the shared bits (small pill buttons, text styles).</summary>
public static class DropCards
{
    public static readonly Brush ChipBg = Frozen(Color.FromRgb(0x2A, 0x2A, 0x2E));
    public static readonly Brush ChipHover = Frozen(Color.FromRgb(0x3A, 0x3A, 0x3F));
    public static readonly Brush Muted = Frozen(Color.FromArgb(0x94, 0xFF, 0xFF, 0xFF));

    public static TextBlock Title(string text) => new()
    {
        Text = text, Foreground = Brushes.White, FontSize = 13.5, FontWeight = FontWeights.Medium,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Sub(string text) => new()
    {
        Text = text, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 2, 0, 0),
    };

    /// <summary>A small rounded pill button.</summary>
    public static Border Chip(string text, Action click, string? tooltip = null)
    {
        var b = new Border
        {
            Background = ChipBg, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 4, 10, 5),
            Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, ToolTip = tooltip,
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 12 },
        };
        b.MouseEnter += (_, _) => b.Background = ChipHover;
        b.MouseLeave += (_, _) => b.Background = ChipBg;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>AirPods-style card when headphones connect: a big headset,
    /// the name, and the battery as a ring (Windows reports one level per
    /// device, so there's no separate left / right / case).</summary>
    public static FrameworkElement Headphones(string name, int? battery)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 3.5,13 V 11 A 8.5,8.5 0 0 1 20.5,11 V 13"),
            Stroke = Brushes.White, StrokeThickness = 1.8, Stretch = Stretch.None,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        var cups = new System.Windows.Shapes.Path
        {
            Data = new GeometryGroup
            {
                Children =
                {
                    new RectangleGeometry(new Rect(2, 12, 5, 8), 2, 2),
                    new RectangleGeometry(new Rect(17, 12, 5, 8), 2, 2),
                },
            },
            Fill = Brushes.White, Stretch = Stretch.None,
        };
        var art = new Viewbox
        {
            Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { icon, cups } },
        };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 10, 0) };
        text.Children.Add(Title(name));
        text.Children.Add(Sub("Connected"));

        var row = new DockPanel { Margin = new Thickness(18, 14, 18, 16), LastChildFill = true };
        DockPanel.SetDock(art, Dock.Left);
        row.Children.Add(art);
        if (battery is { } b)
        {
            var ring = BatteryRing(b);
            DockPanel.SetDock(ring, Dock.Right);
            row.Children.Add(ring);
        }
        row.Children.Add(text);
        return row;
    }

    /// <summary>A notification: app icon and name, title and up to two lines
    /// of text. Clicking it opens the app.</summary>
    public static FrameworkElement Notification(NotificationInfo n, Action open, Action dismiss)
    {
        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(9), ClipToBounds = true, Background = ChipBg,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0),
            Child = n.Logo is null
                ? new TextBlock { Text = n.App.Length > 0 ? n.App[..1] : "•", Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new Image { Source = n.Logo, Stretch = Stretch.UniformToFill },
        };
        icon.Clip = new RectangleGeometry(new Rect(0, 0, 34, 34), 9, 9);

        var close = new TextBlock
        {
            Text = "✕", Foreground = Muted, FontSize = 11, Cursor = Cursors.Hand, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "Close",
        };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; dismiss(); };
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var now = new TextBlock { Text = "now", Foreground = Muted, FontSize = 11, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(now, Dock.Right);
        head.Children.Add(now);
        head.Children.Add(new TextBlock { Text = n.App, Foreground = Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var text = new StackPanel();
        text.Children.Add(head);
        text.Children.Add(new TextBlock
        {
            Text = n.Title, Foreground = Brushes.White, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
        });
        if (n.Body.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = n.Body, Foreground = Frozen(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)), FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 36,
                Margin = new Thickness(0, 1, 0, 0),
            });

        var row = new DockPanel { Margin = new Thickness(16, 12, 16, 14), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        row.MouseLeftButtonUp += (_, _) => { open(); dismiss(); };
        return row;
    }

    /// <summary>A ring that fills with the battery level, the % inside.</summary>
    public static FrameworkElement BatteryRing(int percent)
    {
        const double S = 40, T = 3.5;
        var p = Math.Clamp(percent, 0, 100) / 100.0;
        var color = percent <= 20 ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0x30, 0xD1, 0x58);
        var g = new Grid { Width = S, Height = S, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = ChipBg, StrokeThickness = T });
        if (p > 0)
        {
            var r = (S - T) / 2;
            var c = new Point(S / 2, S / 2);
            var a = Math.Min(p, 0.9999) * 2 * Math.PI;
            var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = new Point(c.X, c.Y - r) };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true));
            g.Children.Add(new System.Windows.Shapes.Path
            {
                Data = new PathGeometry(new[] { fig }), Stroke = Frozen(color), StrokeThickness = T,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        g.Children.Add(new TextBlock
        {
            Text = $"{percent}", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        return g;
    }

    /// <summary>Screenshot thumbnail: drag it into any app, click to open,
    /// Markup opens it in an editor, Copy puts it on the clipboard.</summary>
    public static FrameworkElement Screenshot(string path, Action dismiss, ILogger? log)
    {
        BitmapImage? img = null;
        try
        {
            img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            img.DecodePixelWidth = 360;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
        }
        catch (Exception ex) { log?.LogWarn($"Screenshot preview failed: {ex.Message}"); }

        var thumb = new Border
        {
            Width = 128, Height = 80, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Background = ChipBg, Cursor = Cursors.Hand, ToolTip = "Drag into any app, or click to open",
            Child = img is null ? null : new Image { Source = img, Stretch = Stretch.UniformToFill },
        };
        thumb.Clip = new RectangleGeometry(new Rect(0, 0, 128, 80), 10, 10);
        Point? down = null;
        thumb.MouseLeftButtonDown += (_, e) => { down = e.GetPosition(thumb); thumb.CaptureMouse(); e.Handled = true; };
        thumb.MouseMove += (_, e) =>
        {
            if (down is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(thumb) - d).Length < 6) return;
            down = null;
            thumb.ReleaseMouseCapture();
            var data = new DataObject();
            data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
            if (img is not null) data.SetImage(img);
            try { DragDrop.DoDragDrop(thumb, data, DragDropEffects.Copy); }
            catch (Exception ex) { log?.LogWarn($"Screenshot drag failed: {ex.Message}"); }
            dismiss();
        };
        thumb.MouseLeftButtonUp += (_, e) =>
        {
            thumb.ReleaseMouseCapture();
            if (down is null) return;
            down = null;
            e.Handled = true;
            Open(path, null, log);
            dismiss();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(Chip("Markup", () => { Open(path, "edit", log); dismiss(); }, "Open in an editor"));
        buttons.Children.Add(Chip("Copy", () =>
        {
            try
            {
                var data = new DataObject();
                if (img is not null) data.SetImage(LoadFull(path) ?? img);
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                Clipboard.SetDataObject(data, true);
            }
            catch (Exception ex) { log?.LogWarn($"Screenshot copy failed: {ex.Message}"); }
            dismiss();
        }));
        buttons.Children.Add(Chip("✕", dismiss, "Close"));

        var text = new StackPanel { Margin = new Thickness(14, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Title("Screenshot"));
        text.Children.Add(Sub("Drag into any app"));
        text.Children.Add(buttons);

        var row = new DockPanel { Margin = new Thickness(14, 12, 14, 14) };
        DockPanel.SetDock(thumb, Dock.Left);
        row.Children.Add(thumb);
        row.Children.Add(text);
        return row;
    }

    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico" };
    private static readonly string[] TextExt =
    {
        ".txt", ".md", ".log", ".csv", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".toml",
        ".cs", ".js", ".ts", ".tsx", ".jsx", ".py", ".java", ".c", ".cpp", ".h", ".css", ".html", ".htm", ".ps1", ".sh", ".bat", ".sql", ".lua",
    };

    /// <summary>Quick Look: a big preview of a shelf file — the picture,
    /// the start of a text file, or Windows' own thumbnail (PDF page, video
    /// frame) — with Open and Show in folder.</summary>
    public static FrameworkElement QuickLook(string path, Action dismiss, ILogger? log)
    {
        const double W = 440, MaxH = 300;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var name = Path.GetFileName(path);
        var isDir = Directory.Exists(path);

        FrameworkElement body;
        string info = isDir ? "Folder" : SizeText(path);
        if (!isDir && Array.IndexOf(ImageExt, ext) >= 0 && LoadPreview(path, (int)(W * 1.5)) is { } pic)
        {
            info = $"{pic.PixelWidth} × {pic.PixelHeight} · {info}";
            body = new Image { Source = pic, Stretch = Stretch.Uniform, MaxHeight = MaxH, MaxWidth = W - 28 };
        }
        else if (!isDir && Array.IndexOf(TextExt, ext) >= 0 && ReadStart(path) is { } text)
        {
            body = new Border
            {
                Background = ChipBg, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10),
                MaxHeight = MaxH, ClipToBounds = true,
                Child = new TextBlock
                {
                    Text = text, Foreground = Frozen(Color.FromRgb(0xE5, 0xE5, 0xEA)), FontSize = 11.5,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.NoWrap,
                },
            };
        }
        else if (ShortcutIcons.ShellImage(path, 512, thumbnail: true) is { } thumb)
        {
            body = new Image { Source = thumb, Stretch = Stretch.Uniform, MaxHeight = MaxH, MaxWidth = W - 28 };
        }
        else
        {
            body = Sub("No preview for this file");
        }
        body.HorizontalAlignment = HorizontalAlignment.Center;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(Chip("Open", () => { Open(path, null, log); dismiss(); }));
        buttons.Children.Add(Chip("Show in folder", () =>
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch (Exception ex) { log?.LogWarn(ex.Message); }
            dismiss();
        }));
        buttons.Children.Add(Chip("✕", dismiss, "Close"));
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Title(name));
        title.Children.Add(Sub(info));
        head.Children.Add(title);

        var root = new StackPanel { Margin = new Thickness(14, 12, 14, 14), Width = W };
        root.Children.Add(head);
        root.Children.Add(body);
        return root;
    }

    private static string SizeText(string path)
    {
        try
        {
            var b = new FileInfo(path).Length;
            return b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : b >= 1 << 10 ? $"{b >> 10} KB" : $"{b} bytes";
        }
        catch { return ""; }
    }

    private static BitmapSource? LoadPreview(string path, int width)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = width;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    private static string? ReadStart(string path)
    {
        try
        {
            using var r = new StreamReader(path);
            var lines = new System.Collections.Generic.List<string>();
            string? line;
            while (lines.Count < 22 && (line = r.ReadLine()) is not null)
                lines.Add(line.Length > 90 ? line[..90] + "…" : line);
            return string.Join("\n", lines);
        }
        catch { return null; }
    }

    private static BitmapSource? LoadFull(string path)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    public static void Open(string path, string? verb, ILogger? log)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb ?? "" }); }
        catch (Exception ex)
        {
            if (verb is not null) { Open(path, null, log); return; } // no editor registered: just open it
            log?.LogWarn($"Open {Path.GetFileName(path)} failed: {ex.Message}");
        }
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
