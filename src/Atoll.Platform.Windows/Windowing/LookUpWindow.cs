using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Atoll.Platform.Windows.Interop;
using ILogger = Atoll.Core.Contracts.ILogger;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Look Up: a black card under the pointer with the selected word's
/// definition. Esc or clicking anywhere else closes it.
/// </summary>
public sealed class LookUpWindow : Window
{
    private static LookUpWindow? _open;
    private static object? _voice;

    private readonly StackPanel _body = new() { Margin = new Thickness(16, 13, 16, 14) };
    private readonly CancellationTokenSource _cts = new();
    private IntPtr _hwnd;
    private readonly POINT _at;
    private bool _closing;
    private DateTime _shownAt;
    private static ILogger? _log;

    /// <summary>Reads the selection in the app in front and shows its definition.</summary>
    public static async void Start(ILogger log)
    {
        _log = log;
        GetCursorPos(out var at);
        var selection = await TextActions.GetSelectedTextAsync();
        var word = WordLookup.WordFrom(selection);
        log.LogInfo($"Look Up: {(word is null ? "no word selected" : "\"" + word + "\"")}");
        _open?.Close();
        var w = new LookUpWindow(at);
        _open = w;
        w.Show();
        w.Activate();
        WindowFocus.Take(w._hwnd);
        if (word is null) { w.ShowMessage("Select a word first", "Highlight a word in any app, then press Ctrl+Alt+D."); return; }
        w.ShowMessage(word, "Looking up…");
        try
        {
            var entry = await WordLookup.LookUpAsync(word, w._cts.Token);
            if (w._closing) return;
            if (entry is null) w.ShowNotFound(word); else w.ShowEntry(entry);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.LogWarn($"Look Up: {ex.Message}");
            if (!w._closing) w.ShowMessage(word, "Couldn't reach the dictionary. Check your connection.");
        }
    }

    private LookUpWindow(POINT at)
    {
        _at = at;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Look Up";
        FontFamily = new FontFamily("SF Pro Text, Segoe UI Variable Text, Segoe UI");
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0.5),
            CornerRadius = new CornerRadius(16),
            Width = 340,
            Child = _body,
        };

        SourceInitialized += (_, _) => _hwnd = new WindowInteropHelper(this).Handle;
        SizeChanged += (_, _) => Place();
        Loaded += (_, _) => _shownAt = DateTime.UtcNow;
        ContentRendered += (_, _) => { Activate(); WindowFocus.Take(_hwnd); };
        // Taking focus from another app can bounce it away for a moment: take it
        // back instead of closing. After that, losing focus (a click elsewhere) closes.
        Deactivated += (_, _) =>
        {
            if (DateTime.UtcNow - _shownAt < TimeSpan.FromMilliseconds(700))
                Dispatcher.BeginInvoke(() => { if (!_closing && !IsActive) WindowFocus.Take(_hwnd); });
            else CloseSoon("clicked elsewhere");
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseSoon("Esc"); } };
        Closed += (_, _) => { _cts.Cancel(); if (_open == this) _open = null; };
    }

    private void CloseSoon(string reason = "")
    {
        if (_closing) return;
        _log?.LogInfo($"Look Up: closed ({reason})");
        _closing = true;
        Dispatcher.BeginInvoke(Close);
    }

    private void ShowMessage(string title, string sub)
    {
        _body.Children.Clear();
        _body.Children.Add(DropCards.Title(title));
        var s = DropCards.Sub(sub);
        s.TextWrapping = TextWrapping.Wrap;
        s.TextTrimming = TextTrimming.None;
        _body.Children.Add(s);
    }

    private void ShowNotFound(string word)
    {
        ShowMessage(word, "No definition found.");
        _body.Children.Add(Chips(
            DropCards.Chip("Search the web", () => Open("https://www.bing.com/search?q=define+" + Uri.EscapeDataString(word)))));
    }

    private void ShowEntry(WordEntry e)
    {
        _body.Children.Clear();
        var head = new WrapPanel();
        head.Children.Add(new TextBlock
        {
            Text = e.Word, Foreground = Brushes.White, FontSize = 17, FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Bottom,
        });
        if (e.Phonetic is { } ph)
            head.Children.Add(new TextBlock
            {
                Text = ph, Foreground = DropCards.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1.5),
            });
        _body.Children.Add(head);

        foreach (var s in e.Senses)
        {
            _body.Children.Add(new TextBlock
            {
                Text = s.PartOfSpeech, Foreground = DropCards.Muted, FontSize = 11.5, FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 9, 0, 1),
            });
            _body.Children.Add(new TextBlock
            {
                Text = s.Definition, Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            });
            if (s.Example is { Length: > 0 } ex)
                _body.Children.Add(new TextBlock
                {
                    Text = "“" + ex + "”", Foreground = DropCards.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                });
        }
        if (e.Synonyms.Count > 0)
            _body.Children.Add(new TextBlock
            {
                Text = "Similar: " + string.Join(", ", e.Synonyms), Foreground = DropCards.Muted, FontSize = 12,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0),
            });

        _body.Children.Add(Chips(
            DropCards.Chip("Copy", () => { try { Clipboard.SetText(e.Word); } catch { } CloseSoon("copied"); }),
            DropCards.Chip("Say it", () => Say(e.Word)),
            DropCards.Chip("Wikipedia", () => Open("https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(e.Word)))));
    }

    private static WrapPanel Chips(params UIElement[] chips)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var c in chips) row.Children.Add(c);
        return row;
    }

    private void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        CloseSoon("opened link");
    }

    /// <summary>Speaks with Windows' built-in voice (SAPI).</summary>
    private static void Say(string text)
    {
        try
        {
            _voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!);
            ((dynamic)_voice!).Speak(text, 1 | 2); // async, purge what's still speaking
        }
        catch { }
    }

    /// <summary>Under the pointer, kept on its monitor's work area.</summary>
    private void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        var mon = MonitorFromPoint(_at, 2);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref info);
        var work = info.rcWork;
        int x = _at.X - (int)(24 * dpi.DpiScaleX), y = _at.Y + (int)(22 * dpi.DpiScaleY);
        if (y + h > work.Bottom) y = _at.Y - h - (int)(12 * dpi.DpiScaleY);
        x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - w - 8));
        y = Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - h - 8));
        SetWindowPos(_hwnd, new IntPtr(-1), x, y, 0, 0, 0x0001);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
