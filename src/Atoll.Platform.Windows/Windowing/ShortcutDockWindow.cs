using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ILogger = Atoll.Core.Contracts.ILogger;
using Atoll.Platform.Windows.Interop;
using IOPath = System.IO.Path;
using Path = System.Windows.Shapes.Path;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// The side shortcut dock: a liquid-glass box on the left or right screen
/// edge. Tucked, it is a thin tab; hover it and it springs open to a grid of
/// shortcuts (apps, websites, files, folders, system actions). The pencil
/// edits (wiggle, remove, drag to reorder); "+" opens the add sheet; files and
/// links can be dropped on it.
/// </summary>
public sealed class ShortcutDockWindow : Window
{
    private const double Tile = 44, Gap = 12, PadX = 12, PadY = 14;
    private const double DockW = 2 * Tile + Gap + 2 * PadX; // 124
    private const double SheetW = 284, SheetGap = 14;
    private const double WinW = DockW + SheetGap + SheetW + 14;
    private const double TabW = 7, TabH = 64, Radius = 24;
    private const int CapturePadPx = 40;

    private static readonly Color GlassTint = Color.FromArgb(0x38, 0x1C, 0x1C, 0x1E);
    private static readonly Color SheetTint = Color.FromArgb(0x9E, 0x1C, 0x1C, 0x1E);
    private static readonly Brush Blue = Frozen(Color.FromRgb(0x0A, 0x84, 0xFF));
    private static readonly Brush Field = Frozen(Color.FromArgb(0x66, 0x3A, 0x3A, 0x3C));
    private static readonly Brush RowHover = Frozen(Color.FromArgb(0x40, 0x76, 0x76, 0x80));
    private static readonly Brush Muted = Frozen(Color.FromArgb(0xB0, 0xEB, 0xEB, 0xF5));
    private static readonly Brush Danger = Frozen(Color.FromRgb(0xFF, 0x6B, 0x60));

    private readonly ShortcutStore _store;
    private readonly ILogger? _logger;
    private readonly bool _right;
    private readonly bool _glass;

    private readonly Grid _root = new() { Width = WinW };
    private readonly GlassPanel _tab;
    private readonly GlassPanel _dock;
    private readonly GlassPanel _sheet;
    private readonly TranslateTransform _dockSlide = new();
    private readonly Grid _tiles = new() { Margin = new Thickness(7, 7, 0, 0) };
    private readonly ScrollViewer _scroll;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Border _label;
    private readonly TextBlock _labelText;

    private IntPtr _hwnd;
    private bool _open, _editing, _sheetOpen, _dialogOpen, _hiddenForFullscreen;
    private readonly DispatcherTimer _openDelay = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private DateTime _outsideSince = DateTime.MaxValue;
    private Timer? _capture;
    private int _capturing;
    private int _fullscreenTicks;
    private readonly Dictionary<string, BitmapSource?> _icons = new();

    // Drag-to-reorder (edit mode).
    private FrameworkElement? _pressTile;
    private DockShortcut? _pressItem;
    private Point _pressAt;
    private bool _reordering;

    public ShortcutDockWindow(ShortcutStore store, bool right, bool glass, ILogger? logger = null)
    {
        _store = store;
        _right = right;
        _glass = glass && TransparencyEnabled();
        _logger = logger;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = WinW;
        Title = "Atoll shortcuts";
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var edge = _right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var inner = _right ? new CornerRadius(Radius, 0, 0, Radius) : new CornerRadius(0, Radius, Radius, 0);

        // Tucked tab.
        _tab = new GlassPanel(Color.FromArgb(0x60, 0x1C, 0x1C, 0x1E), Colors.Black)
        {
            Width = TabW, Height = TabH, Glass = _glass,
            Radius = _right ? new CornerRadius(5, 0, 0, 5) : new CornerRadius(0, 5, 5, 0),
            HorizontalAlignment = edge, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        _tab.MouseEnter += (_, _) => _openDelay.Start();
        _tab.MouseLeave += (_, _) => _openDelay.Stop();
        _tab.MouseLeftButtonUp += (_, _) => Open();
        _openDelay.Tick += (_, _) => { _openDelay.Stop(); Open(); };

        // The dock.
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _tiles,
            // Room inside the scroll area for the edit badges that sit
            // past each tile's top-left corner.
            Margin = new Thickness(PadX - 7, PadY - 7, PadX, PadY),
        };
        _dock = new GlassPanel(GlassTint, Colors.Black)
        {
            Width = DockW, Glass = _glass, Radius = inner,
            HorizontalAlignment = edge, VerticalAlignment = VerticalAlignment.Center,
            Child = _scroll, RenderTransform = _dockSlide, Opacity = 0, IsHitTestVisible = false,
            AllowDrop = true,
        };
        _dockSlide.X = _right ? DockW + 20 : -(DockW + 20);
        _dock.DragEnter += OnDragOver;
        _dock.DragOver += OnDragOver;
        _dock.Drop += OnDrop;
        _tab.AllowDrop = true;
        _tab.DragEnter += (_, e) => { Open(); OnDragOver(_tab, e); };

        // The add sheet.
        _sheet = new GlassPanel(SheetTint, Color.FromRgb(0x1C, 0x1C, 0x1E))
        {
            Width = SheetW, Glass = _glass, Radius = new CornerRadius(20),
            HorizontalAlignment = edge, VerticalAlignment = VerticalAlignment.Center,
            Margin = _right ? new Thickness(0, 0, DockW + SheetGap, 0) : new Thickness(DockW + SheetGap, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        // Name label shown beside a hovered tile.
        _labelText = new TextBlock { Foreground = Brushes.White, FontSize = 12 };
        _label = new Border
        {
            Background = Frozen(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E)),
            BorderBrush = Frozen(Color.FromArgb(0x50, 255, 255, 255)),
            BorderThickness = new Thickness(0.5),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 4, 10, 5),
            Child = _labelText,
            Opacity = 0,
        };
        _overlay.Children.Add(_label);

        _root.Children.Add(_sheet);
        _root.Children.Add(_dock);
        _root.Children.Add(_tab);
        _root.Children.Add(_overlay);
        Content = _root;

        _watch.Tick += (_, _) => Watch();
        Deactivated += (_, _) =>
        {
            if (_dialogOpen) return;
            if (_sheetOpen) CloseSheet();
            if (_editing) SetEditing(false);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (_sheetOpen) CloseSheet(); else Tuck(); e.Handled = true; }
            if (e.Key == Key.Enter && _sheetOpen) { Commit(); e.Handled = true; }
            if (e.Key == Key.F9 && SnapshotDir is not null) Snapshot("f9");
        };
        SizeChanged += (_, _) => Place();
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) =>
        {
            _capture?.Dispose();
            _watch.Stop();
            _store.Changed -= OnStoreChanged;
        };
        _store.Changed += OnStoreChanged;

        BuildTiles();
        EnsureIcons();
    }

    // ==================================================================
    // Window plumbing
    // ==================================================================

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        // The glass samples the screen behind it; leave itself out of that
        // (this also keeps the dock out of screenshots and screen shares).
        if (_glass) SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        Place();
        _watch.Start();
        _capture = new Timer(_ => CaptureTick(), null, 200, 1000);
    }

    private void Place()
    {
        var wa = SystemParameters.WorkArea;
        _scroll.MaxHeight = Math.Max(Tile * 3, wa.Height - 160);
        Left = _right ? wa.Right - WinW : wa.Left;
        Top = wa.Top + Math.Max(0, (wa.Height - ActualHeight) / 2);
    }

    private static bool TransparencyEnabled()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("EnableTransparency") is not int v || v != 0;
        }
        catch { return true; }
    }

    // ==================================================================
    // Glass: capture what is behind the window, blur it in each panel
    // ==================================================================

    private void CaptureTick()
    {
        if (!_glass || _hwnd == IntPtr.Zero || Interlocked.Exchange(ref _capturing, 1) == 1) return;
        try
        {
            if (!GetWindowRect(_hwnd, out var r)) return;
            int x = r.Left - CapturePadPx, y = r.Top - CapturePadPx;
            int w = r.Right - r.Left + 2 * CapturePadPx, h = r.Bottom - r.Top + 2 * CapturePadPx;
            if (w <= 0 || h <= 0) return;
            var img = Grab(x, y, w, h);
            if (img is null) return;
            Dispatcher.BeginInvoke(() => ApplyBackdrop(img), DispatcherPriority.Render);
        }
        catch { /* a missed frame */ }
        finally { Interlocked.Exchange(ref _capturing, 0); }
    }

    /// <summary>Test aid: with ATOLL_DOCK_SNAPSHOTS set to a folder, each
    /// state change saves the dock as drawn (the glass keeps it out of
    /// ordinary screenshots).</summary>
    private static readonly string? SnapshotDir = Environment.GetEnvironmentVariable("ATOLL_DOCK_SNAPSHOTS");

    private void Snapshot(string name)
    {
        if (SnapshotDir is null) return;
        var t = new DispatcherTimer { Interval = Ms(700) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var rtb = new RenderTargetBitmap((int)(_root.ActualWidth * dpi.DpiScaleX), (int)(_root.ActualHeight * dpi.DpiScaleY),
                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                rtb.Render(_root);
                ShortcutIcons.SavePng(rtb, IOPath.Combine(SnapshotDir, $"{DateTime.Now:HHmmss}-{name}.png"));
            }
            catch (Exception ex) { _logger?.LogWarn($"Dock snapshot failed: {ex.Message}"); }
        };
        t.Start();
    }

    private void ApplyBackdrop(BitmapSource img)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var panel in new[] { _tab, _dock, _sheet })
        {
            if (panel.Visibility != Visibility.Visible || panel.ActualWidth <= 0) continue;
            var b = panel.TransformToAncestor(_root).TransformBounds(new Rect(panel.RenderSize));
            b.Inflate(GlassPanel.BlurPad, GlassPanel.BlurPad);
            panel.SetBackdrop(img, new Rect(
                b.X * dpi.DpiScaleX + CapturePadPx, b.Y * dpi.DpiScaleY + CapturePadPx,
                b.Width * dpi.DpiScaleX, b.Height * dpi.DpiScaleY));
        }
    }

    private void SetCaptureRate()
    {
        var ms = _hiddenForFullscreen ? Timeout.Infinite : _open ? 80 : 1000;
        _capture?.Change(_open ? 0 : ms, ms);
    }

    private static BitmapSource? Grab(int x, int y, int w, int h)
    {
        var sdc = GetDC(IntPtr.Zero);
        var mdc = CreateCompatibleDC(sdc);
        var bmp = CreateCompatibleBitmap(sdc, w, h);
        var old = SelectObject(mdc, bmp);
        try
        {
            var ok = BitBlt(mdc, 0, 0, w, h, sdc, x, y, SRCCOPY);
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

    // ==================================================================
    // Open / tuck
    // ==================================================================

    private void Open()
    {
        if (_open || _hiddenForFullscreen) return;
        _open = true;
        _outsideSince = DateTime.MaxValue;
        _dock.IsHitTestVisible = true;
        var spring = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut };
        _dockSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Ms(380)) { EasingFunction = spring });
        _dock.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(160)));
        _tab.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(120)));
        _tab.IsHitTestVisible = false;
        SetCaptureRate();
        _logger?.LogInfo("Dock: open");
        Snapshot("open");
    }

    private void Tuck()
    {
        if (!_open) return;
        if (_sheetOpen) CloseSheet();
        if (_editing) SetEditing(false);
        _open = false;
        HideLabel();
        _dock.IsHitTestVisible = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        _dockSlide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(_right ? DockW + 20 : -(DockW + 20), Ms(240)) { EasingFunction = ease });
        _dock.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(240)));
        _tab.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(200)) { BeginTime = Ms(120) });
        _tab.IsHitTestVisible = true;
        SetCaptureRate();
        _logger?.LogInfo("Dock: tucked");
        Snapshot("tucked");
    }

    /// <summary>Tucks once the pointer has been away for a moment; hides over
    /// fullscreen apps.</summary>
    private void Watch()
    {
        if (++_fullscreenTicks % 8 == 0 && _hwnd != IntPtr.Zero)
        {
            var fs = FullscreenDetector.FullscreenProcessOnMonitorOf(_hwnd) is not null;
            if (fs != _hiddenForFullscreen)
            {
                _hiddenForFullscreen = fs;
                if (fs) Tuck();
                _root.Visibility = fs ? Visibility.Hidden : Visibility.Visible;
                SetCaptureRate();
            }
        }

        if (!_open || _sheetOpen || _editing || _dialogOpen || _reordering) { _outsideSince = DateTime.MaxValue; return; }
        if (CursorOver(_dock, 10))
        {
            _outsideSince = DateTime.MaxValue;
            return;
        }
        if (_outsideSince == DateTime.MaxValue) _outsideSince = DateTime.UtcNow;
        else if (DateTime.UtcNow - _outsideSince > TimeSpan.FromMilliseconds(450)) Tuck();
    }

    private bool CursorOver(FrameworkElement el, double margin)
    {
        if (!GetCursorPos(out var p) || PresentationSource.FromVisual(el) is null) return false;
        var tl = el.PointToScreen(new Point(-margin, -margin));
        var br = el.PointToScreen(new Point(el.ActualWidth + margin, el.ActualHeight + margin));
        return p.X >= tl.X && p.X <= br.X && p.Y >= tl.Y && p.Y <= br.Y;
    }

    // ==================================================================
    // Tiles
    // ==================================================================

    private void OnStoreChanged() => Dispatcher.BeginInvoke(() => { BuildTiles(); EnsureIcons(); });

    private void BuildTiles()
    {
        _tiles.Children.Clear();
        _tiles.RowDefinitions.Clear();
        _tiles.ColumnDefinitions.Clear();
        _tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Tile) });
        _tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
        _tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Tile) });

        var cells = new List<FrameworkElement>();
        foreach (var s in _store.Items) cells.Add(MakeTile(s));
        cells.Add(MakeTool(AddGlyph, "Add shortcut", () => OpenSheet()));
        cells.Add(MakeTool(_editing ? CheckGlyph : PencilGlyph, _editing ? "Done" : "Edit", () => SetEditing(!_editing)));

        for (int i = 0; i < cells.Count; i++)
        {
            int row = i / 2;
            while (_tiles.RowDefinitions.Count <= row * 2)
            {
                if (_tiles.RowDefinitions.Count > 0) _tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Gap) });
                _tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Tile) });
            }
            Grid.SetRow(cells[i], row * 2);
            Grid.SetColumn(cells[i], (i % 2) * 2);
            _tiles.Children.Add(cells[i]);
        }
    }

    private FrameworkElement MakeTile(DockShortcut s)
    {
        var scale = new ScaleTransform(1, 1);
        var rotate = new RotateTransform();
        var move = new TranslateTransform();
        var face = new Grid { Width = Tile, Height = Tile };
        face.Children.Add(TileFace(s));

        var tile = new Grid
        {
            Width = Tile, Height = Tile, Background = Brushes.Transparent, Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { scale, rotate, move } },
            Tag = s,
        };
        tile.Children.Add(face);

        if (_editing)
        {
            var badge = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
                Background = Frozen(Color.FromRgb(0x48, 0x48, 0x4A)),
                BorderBrush = Frozen(Color.FromArgb(0x60, 255, 255, 255)), BorderThickness = new Thickness(0.5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(-6, -6, 0, 0), Cursor = Cursors.Arrow,
                Child = new Rectangle { Width = 8, Height = 1.8, Fill = Brushes.White, RadiusX = 0.9, RadiusY = 0.9 },
            };
            // Down, and handled: the tile captures the mouse on press.
            badge.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _logger?.LogInfo($"Dock: removed {s.Name}");
                _store.Remove(s);
            };
            tile.Children.Add(badge);
            var phase = Random.Shared.Next(140);
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-2.2, 2.2, Ms(140))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = Ms(-phase),
            });
        }

        tile.MouseEnter += (_, _) =>
        {
            if (_reordering) return;
            Spring(scale, 1.12);
            ShowLabel(tile, s.Name);
        };
        tile.MouseLeave += (_, _) =>
        {
            Spring(scale, 1);
            HideLabel();
        };
        tile.MouseLeftButtonDown += (_, e) =>
        {
            _pressTile = tile;
            _pressItem = s;
            _pressAt = e.GetPosition(_tiles);
            Spring(scale, _editing ? 1.12 : 0.9);
            tile.CaptureMouse();
            e.Handled = true;
        };
        tile.MouseMove += (_, e) =>
        {
            if (!_editing || _pressTile != tile || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_tiles);
            if (!_reordering && (p - _pressAt).Length < 5) return;
            _reordering = true;
            HideLabel();
            Panel.SetZIndex(tile, 10);
            move.X = p.X - _pressAt.X;
            move.Y = p.Y - _pressAt.Y;
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            tile.ReleaseMouseCapture();
            var wasPressed = _pressTile == tile;
            _pressTile = null;
            Spring(scale, tile.IsMouseOver ? 1.12 : 1);
            if (!wasPressed) return;
            e.Handled = true;
            if (_reordering)
            {
                _reordering = false;
                var p = e.GetPosition(_tiles);
                int col = p.X < Tile + Gap / 2 ? 0 : 1;
                int row = (int)Math.Max(0, Math.Floor((p.Y + Gap / 2) / (Tile + Gap)));
                var index = Math.Min(row * 2 + col, _store.Items.Count - 1);
                _logger?.LogInfo($"Dock: moved {s.Name} to {index}");
                _store.Move(s, index); // rebuilds the tiles
                return;
            }
            if (!_editing) Launch(s, tile);
        };
        return tile;
    }

    private FrameworkElement MakeTool(Geometry glyph, string name, Action click)
    {
        var scale = new ScaleTransform(1, 1);
        var tile = new Border
        {
            Width = Tile, Height = Tile, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
            Background = _glass ? Frozen(Color.FromArgb(0x2E, 255, 255, 255)) : Frozen(Color.FromRgb(0x1C, 0x1C, 0x1E)),
            BorderBrush = _glass ? Frozen(Color.FromArgb(0x55, 255, 255, 255)) : null,
            BorderThickness = new Thickness(_glass ? 0.5 : 0),
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale,
            Child = new Path
            {
                Data = glyph, Stroke = _editing && name == "Done" ? Blue : Frozen(Color.FromArgb(0xE6, 255, 255, 255)),
                StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, Width = 18, Height = 18, Stretch = Stretch.Uniform,
            },
        };
        tile.MouseEnter += (_, _) => { Spring(scale, 1.12); ShowLabel(tile, name); };
        tile.MouseLeave += (_, _) => { Spring(scale, 1); HideLabel(); };
        tile.MouseLeftButtonDown += (_, e) => { Spring(scale, 0.9); e.Handled = true; };
        tile.MouseLeftButtonUp += (_, e) => { Spring(scale, 1.12); e.Handled = true; click(); };
        return tile;
    }

    /// <summary>What a tile shows: the app / file icon, the site's icon on a
    /// white tile (or full-bleed when it is a full picture), else a letter.</summary>
    private UIElement TileFace(DockShortcut s)
    {
        var icon = TileIcon(s);
        if (icon is not null && s.Kind == ShortcutKind.Website)
        {
            if (ShortcutIcons.IsFullBleed(icon))
                return new Border
                {
                    CornerRadius = new CornerRadius(12), ClipToBounds = true,
                    Child = new Image { Source = icon, Stretch = Stretch.UniformToFill },
                    Clip = GlassPanel.Rounded(Tile, Tile, new CornerRadius(12)),
                };
            return new Border
            {
                CornerRadius = new CornerRadius(12), Background = Brushes.White,
                Child = new Image { Source = icon, Width = 26, Height = 26, Stretch = Stretch.Uniform },
            };
        }
        if (icon is not null)
            return new Image { Source = icon, Width = 40, Height = 40, Stretch = Stretch.Uniform };
        if (s.Kind == ShortcutKind.System && s.Target == "lock")
            return new Border
            {
                CornerRadius = new CornerRadius(12), Background = Blue,
                Child = new Path { Data = LockGlyph, Fill = Brushes.White, Width = 18, Height = 22, Stretch = Stretch.Uniform },
            };
        return LetterTile(s.Name);
    }

    private static UIElement LetterTile(string name)
    {
        var palette = new[] { 0xFF375F, 0xFF9F0A, 0x30D158, 0x0A84FF, 0x5E5CE6, 0xBF5AF2, 0x64D2FF, 0xFF453A };
        var c = palette[(int)((uint)name.GetHashCode() % (uint)palette.Length)];
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Frozen(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)),
            Child = new TextBlock
            {
                Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?",
                Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private BitmapSource? TileIcon(DockShortcut s)
    {
        if (_icons.TryGetValue(s.Id, out var cached)) return cached;
        var img = ShortcutIcons.LoadPng(_store.IconPath(s));
        if (img is not null) _icons[s.Id] = img;
        return img;
    }

    /// <summary>Makes any missing icons: shell icons now, website icons in
    /// the background (the tile updates when one arrives).</summary>
    private void EnsureIcons()
    {
        foreach (var s in _store.Items.ToList())
        {
            if (File.Exists(_store.IconPath(s))) continue;
            if (s.Kind == ShortcutKind.Website)
            {
                if (ShortcutLauncher.NormalizeUrl(s.Target) is not { } url) continue;
                _ = Task.Run(async () =>
                {
                    var img = await ShortcutIcons.FetchFaviconAsync(url);
                    if (img is null) return;
                    ShortcutIcons.SavePng(img, _store.IconPath(s));
                    await Dispatcher.InvokeAsync(() => { _icons.Remove(s.Id); BuildTiles(); });
                });
                continue;
            }
            if (ShellIconFor(s) is { } icon)
            {
                try { ShortcutIcons.SavePng(icon, _store.IconPath(s)); } catch { /* read-only disk */ }
                _icons[s.Id] = icon;
            }
        }
        BuildTiles();
    }

    private static BitmapSource? ShellIconFor(DockShortcut s)
    {
        if (s.Kind == ShortcutKind.App && AppLauncher.AppTarget(s.Target) is { } exe && ShortcutIcons.ShellIcon(exe) is { } exeIcon)
            return exeIcon;
        var name = ShortcutIcons.ShellNameFor(s);
        return name.Length == 0 ? null : ShortcutIcons.ShellIcon(name);
    }

    private void Launch(DockShortcut s, FrameworkElement tile)
    {
        _logger?.LogInfo($"Dock: open {s.Name} ({s.Kind})");
        var error = ShortcutLauncher.Launch(s, _hwnd);
        if (error is not null)
        {
            _logger?.LogWarn($"Dock: {error}");
            ShowLabel(tile, error, isError: true);
            return;
        }
        var t = new DispatcherTimer { Interval = Ms(260) };
        t.Tick += (_, _) => { t.Stop(); Tuck(); };
        t.Start();
    }

    private void SetEditing(bool on)
    {
        _editing = on;
        HideLabel();
        BuildTiles();
        if (on) Snapshot("editing");
    }

    private void ShowLabel(FrameworkElement anchor, string text, bool isError = false)
    {
        if (_sheetOpen) return;
        _labelText.Text = text;
        _labelText.Foreground = isError ? Danger : Brushes.White;
        // The border would hand back its old size for the new text.
        _labelText.InvalidateMeasure();
        _label.InvalidateMeasure();
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = anchor.TranslatePoint(new Point(0, anchor.ActualHeight / 2), _root);
        var w = _label.DesiredSize.Width;
        var dockLeft = _right ? WinW - DockW : 0;
        Canvas.SetLeft(_label, _right ? dockLeft - w - 10 : DockW + 10);
        Canvas.SetTop(_label, at.Y - _label.DesiredSize.Height / 2);
        _label.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(110)));
    }

    private void HideLabel() => _label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(90)));

    // ==================================================================
    // Drop files / links on the dock
    // ==================================================================

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || DroppedUrl(e.Data) is not null
            ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            foreach (var p in paths)
            {
                var folder = Directory.Exists(p);
                if (!folder && !File.Exists(p)) continue;
                var name = folder ? new DirectoryInfo(p).Name : IOPath.GetFileNameWithoutExtension(p);
                AddShortcut(DockShortcut.Create(folder ? ShortcutKind.Folder : ShortcutKind.File, name, p));
            }
            return;
        }
        if (DroppedUrl(e.Data) is { } url)
            AddShortcut(DockShortcut.Create(ShortcutKind.Website, ShortcutLauncher.NameFromUrl(url), url.AbsoluteUri));
    }

    private static Uri? DroppedUrl(IDataObject data)
    {
        foreach (var format in new[] { "UniformResourceLocatorW", DataFormats.UnicodeText, DataFormats.Text })
        {
            if (!data.GetDataPresent(format)) continue;
            var raw = data.GetData(format);
            var text = raw switch
            {
                string s => s,
                MemoryStream ms => System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0'),
                _ => null,
            };
            if (text?.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase) == true
                && ShortcutLauncher.NormalizeUrl(text.Trim().Split('\n')[0]) is { } u) return u;
        }
        return null;
    }

    private void AddShortcut(DockShortcut s, BitmapSource? icon = null)
    {
        if (icon is not null)
        {
            try { ShortcutIcons.SavePng(icon, _store.IconPath(s)); } catch { /* fetch again later */ }
            _icons[s.Id] = icon;
        }
        _logger?.LogInfo($"Dock: added {s.Name} ({s.Kind})");
        _store.Add(s); // rebuilds and fills in missing icons
    }

    // ==================================================================
    // Add sheet
    // ==================================================================

    private enum SheetTab { App, Website, File, System }

    private SheetTab _tab_ = SheetTab.Website;
    private Func<(DockShortcut? Item, BitmapSource? Icon, string? Error)>? _commit;
    private TextBlock? _error;

    private void OpenSheet(SheetTab? tab = null)
    {
        if (tab is { } t) _tab_ = t;
        _sheetOpen = true;
        HideLabel();
        _sheet.Visibility = Visibility.Visible;
        BuildSheet();
        _sheet.Opacity = 0;
        var slide = new TranslateTransform(_right ? 16 : -16, 0);
        _sheet.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Ms(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _sheet.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(180)));
        Activate();
        SetCaptureRate();
        Snapshot("sheet-" + _tab_);
    }

    private void CloseSheet()
    {
        _sheetOpen = false;
        _commit = null;
        _sheet.Visibility = Visibility.Collapsed;
        _sheet.Child = null;
    }

    private void BuildSheet()
    {
        var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        panel.Children.Add(new TextBlock { Text = "Add shortcut", Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

        // Segmented control.
        var seg = new Grid { Margin = new Thickness(0, 0, 0, 12), Height = 28 };
        var segBg = new Border { CornerRadius = new CornerRadius(9), Background = Field };
        seg.Children.Add(segBg);
        var segRow = new UniformGrid4();
        foreach (var t in new[] { SheetTab.App, SheetTab.Website, SheetTab.File, SheetTab.System })
        {
            var on = t == _tab_;
            var b = new Border
            {
                CornerRadius = new CornerRadius(7), Margin = new Thickness(2), Cursor = Cursors.Hand,
                Background = on ? Frozen(Color.FromArgb(0xCC, 0x63, 0x63, 0x66)) : Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = t.ToString(), FontSize = 12, Foreground = on ? Brushes.White : Muted,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var tab = t;
            b.MouseLeftButtonUp += (_, _) => { _tab_ = tab; BuildSheet(); Snapshot("sheet-" + tab); };
            segRow.Add(b);
        }
        seg.Children.Add(segRow.Grid);
        panel.Children.Add(seg);

        var body = new StackPanel { MinHeight = 232 };
        _commit = _tab_ switch
        {
            SheetTab.App => AppBody(body),
            SheetTab.Website => WebsiteBody(body),
            SheetTab.File => FileBody(body),
            _ => SystemBody(body),
        };
        panel.Children.Add(body);

        _error = new TextBlock { Foreground = Danger, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };
        panel.Children.Add(_error);

        var buttons = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var cancel = SheetButton("Cancel", Field, CloseSheet);
        var add = SheetButton("Add", Blue, Commit);
        Grid.SetColumn(add, 2);
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        panel.Children.Add(buttons);

        _sheet.Child = panel;
    }

    private void ShowError(string text)
    {
        if (_error is null) return;
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        if (_error is not null) _error.Visibility = Visibility.Collapsed;
    }

    private void Commit()
    {
        if (_commit is null) return;
        var (item, icon, error) = _commit();
        if (error is not null) { ShowError(error); return; }
        if (item is null) return;
        CloseSheet();
        AddShortcut(item, icon);
    }

    private Func<(DockShortcut?, BitmapSource?, string?)> AppBody(StackPanel body)
    {
        var all = AppLauncher.InstalledApps();
        (string Name, string Id)? picked = null;
        var shown = new List<(string Name, string Id)>();
        var (box, input) = TextField("Search apps");
        body.Children.Add(box);
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        body.Children.Add(list);

        void Fill()
        {
            list.Children.Clear();
            shown.Clear();
            var q = input.Text.Trim();
            var matches = q.Length == 0
                ? all.Take(6)
                : all.Select(a => (a, score: AppLauncher.Score(q, a.Name)))
                    .Where(x => x.score >= 0.5 || x.a.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.score).Take(6).Select(x => x.a);
            foreach (var a in matches)
            {
                var app = a;
                shown.Add(a);
                var icon = ShellIconFor(DockShortcut.Create(ShortcutKind.App, a.Name, a.Id));
                var row = Row(icon is not null ? new Image { Source = icon, Width = 26, Height = 26 } : LetterTile(a.Name), a.Name, picked?.Id == a.Id);
                // Click selects; double-click adds. Down, not up: the
                // first click rebuilds the rows.
                row.MouseLeftButtonDown += (_, e) =>
                {
                    picked = app;
                    ClearError();
                    if (e.ClickCount >= 2) { Commit(); return; }
                    Dispatcher.BeginInvoke(Fill);
                };
                list.Children.Add(row);
            }
            if (list.Children.Count == 0)
                list.Children.Add(new TextBlock { Text = "No app with that name", Foreground = Muted, FontSize = 12, Margin = new Thickness(4, 8, 0, 0) });
        }

        input.TextChanged += (_, _) => { picked = null; ClearError(); Fill(); };
        Fill();
        input.Loaded += (_, _) => Dispatcher.BeginInvoke(() => Keyboard.Focus(input), DispatcherPriority.Input);
        return () =>
        {
            // Enter after typing takes the best match.
            var choice = picked ?? (input.Text.Trim().Length > 0 && shown.Count > 0 ? shown[0] : null);
            if (choice is not { } p) return (null, null, "Pick an app first");
            var s = DockShortcut.Create(ShortcutKind.App, p.Name, p.Id);
            return (s, ShellIconFor(s), null);
        };
    }

    private Func<(DockShortcut?, BitmapSource?, string?)> WebsiteBody(StackPanel body)
    {
        var (urlBox, url) = TextField("youtube.com");
        var (nameBox, name) = TextField("Name");
        nameBox.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(Caption("Address"));
        body.Children.Add(urlBox);
        body.Children.Add(Caption("Name"));
        body.Children.Add(nameBox);

        var preview = new Grid { Width = Tile, Height = Tile };
        var status = new TextBlock { Foreground = Muted, FontSize = 12, Text = "Type an address", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        previewRow.Children.Add(preview);
        previewRow.Children.Add(status);
        body.Children.Add(previewRow);

        BitmapSource? icon = null;
        var nameEdited = false;
        CancellationTokenSource? cts = null;
        var debounce = new DispatcherTimer { Interval = Ms(650) };

        void Preview()
        {
            preview.Children.Clear();
            var n = name.Text.Trim().Length > 0 ? name.Text.Trim() : "?";
            preview.Children.Add(icon is null ? LetterTile(n) : WebFace(icon));
        }

        debounce.Tick += async (_, _) =>
        {
            debounce.Stop();
            cts?.Cancel();
            if (ShortcutLauncher.NormalizeUrl(url.Text) is not { } u) { status.Text = "Type an address"; return; }
            var mine = cts = new CancellationTokenSource();
            status.Text = "Getting the site's icon…";
            try
            {
                var got = await Task.Run(() => ShortcutIcons.FetchFaviconAsync(u, mine.Token));
                if (mine.IsCancellationRequested) return;
                icon = got;
                status.Text = got is null ? "No icon found; a letter is used" : u.Host;
                Preview();
            }
            catch (OperationCanceledException) { }
        };

        url.TextChanged += (_, _) =>
        {
            ClearError();
            icon = null;
            if (!nameEdited && ShortcutLauncher.NormalizeUrl(url.Text) is { } u) name.Text = ShortcutLauncher.NameFromUrl(u);
            Preview();
            debounce.Stop();
            debounce.Start();
        };
        name.TextChanged += (_, _) => { if (name.IsKeyboardFocused) nameEdited = true; Preview(); };
        Preview();
        url.Loaded += (_, _) => Dispatcher.BeginInvoke(() => Keyboard.Focus(url), DispatcherPriority.Input);

        return () =>
        {
            if (ShortcutLauncher.NormalizeUrl(url.Text) is not { } u) return (null, null, "Enter a website address, like youtube.com");
            var n = name.Text.Trim().Length > 0 ? name.Text.Trim() : ShortcutLauncher.NameFromUrl(u);
            cts?.Cancel();
            return (DockShortcut.Create(ShortcutKind.Website, n, u.AbsoluteUri), icon, null);
        };
    }

    private static UIElement WebFace(BitmapSource icon) =>
        ShortcutIcons.IsFullBleed(icon)
            ? new Border { Clip = GlassPanel.Rounded(Tile, Tile, new CornerRadius(12)), Child = new Image { Source = icon, Stretch = Stretch.UniformToFill } }
            : new Border { CornerRadius = new CornerRadius(12), Background = Brushes.White, Child = new Image { Source = icon, Width = 26, Height = 26 } };

    private Func<(DockShortcut?, BitmapSource?, string?)> FileBody(StackPanel body)
    {
        string? path = null;
        var chosen = new TextBlock { Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 10, 0, 0) };

        void Pick(bool folder)
        {
            _dialogOpen = true;
            try
            {
                if (folder)
                {
                    var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder for the dock" };
                    if (d.ShowDialog(this) == true) path = d.FolderName;
                }
                else
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose a file for the dock", DereferenceLinks = false };
                    if (d.ShowDialog(this) == true) path = d.FileName;
                }
            }
            finally
            {
                _dialogOpen = false;
                Activate();
            }
            if (path is not null) { chosen.Text = path; ClearError(); }
        }

        var file = Row(LetterGlyph(FileGlyph, Color.FromRgb(0x8E, 0x8E, 0x93)), "Choose a file…", false);
        file.MouseLeftButtonUp += (_, _) => Pick(false);
        var folder = Row(LetterGlyph(FolderGlyph, Color.FromRgb(0xFF, 0x9F, 0x0A)), "Choose a folder…", false);
        folder.MouseLeftButtonUp += (_, _) => Pick(true);
        body.Children.Add(file);
        body.Children.Add(folder);
        body.Children.Add(chosen);
        body.Children.Add(new TextBlock { Text = "You can also drop files and folders on the dock.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10, 0, 0) });

        return () =>
        {
            if (path is null) return (null, null, "Choose a file or folder first");
            var isFolder = Directory.Exists(path);
            var n = isFolder ? new DirectoryInfo(path).Name : IOPath.GetFileNameWithoutExtension(path);
            var s = DockShortcut.Create(isFolder ? ShortcutKind.Folder : ShortcutKind.File, n, path);
            return (s, ShellIconFor(s), null);
        };
    }

    private Func<(DockShortcut?, BitmapSource?, string?)> SystemBody(StackPanel body)
    {
        SystemShortcuts.Item? picked = null;
        void Fill()
        {
            body.Children.Clear();
            foreach (var it in SystemShortcuts.All)
            {
                var item = it;
                var probe = DockShortcut.Create(ShortcutKind.System, it.Name, it.Key);
                var icon = it.IconSource is null ? null : ShortcutIcons.ShellIcon(it.IconSource);
                UIElement glyph = icon is not null ? new Image { Source = icon, Width = 24, Height = 24 } : new Grid { Width = 26, Height = 26, Children = { TileFace(probe) } };
                var row = Row(glyph, it.Name, picked?.Key == it.Key);
                // Click selects; double-click adds. Down, not up: the
                // first click rebuilds the rows.
                row.MouseLeftButtonDown += (_, e) =>
                {
                    picked = item;
                    ClearError();
                    if (e.ClickCount >= 2) { Commit(); return; }
                    Dispatcher.BeginInvoke(Fill);
                };
                body.Children.Add(row);
            }
        }
        Fill();
        return () =>
        {
            if (picked is null) return (null, null, "Pick one first");
            var s = DockShortcut.Create(ShortcutKind.System, picked.Name, picked.Key);
            return (s, ShellIconFor(s), null);
        };
    }

    // ── sheet building blocks ─────────────────────────────────────────────

    private static TextBlock Caption(string text) => new()
    {
        Text = text, Foreground = Muted, FontSize = 11.5, Margin = new Thickness(2, 6, 0, 4),
    };

    private static (Border Box, TextBox Input) TextField(string placeholder)
    {
        var input = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White,
            CaretBrush = Brushes.White, FontSize = 13, Padding = new Thickness(6, 6, 6, 6),
            SelectionBrush = Blue, VerticalContentAlignment = VerticalAlignment.Center,
        };
        var hint = new TextBlock
        {
            Text = placeholder, Foreground = Frozen(Color.FromArgb(0x80, 0xEB, 0xEB, 0xF5)), FontSize = 13,
            Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        input.TextChanged += (_, _) => hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.Children.Add(hint);
        grid.Children.Add(input);
        return (new Border { CornerRadius = new CornerRadius(9), Background = Field, Child = grid }, input);
    }

    private static Border Row(UIElement icon, string text, bool selected)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new Grid { Width = 28, Height = 28, Children = { icon } });
        sp.Children.Add(new TextBlock
        {
            Text = text, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190,
        });
        var row = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 6, 3), Cursor = Cursors.Hand,
            Background = selected ? Frozen(Color.FromArgb(0x70, 0x0A, 0x84, 0xFF)) : Brushes.Transparent, Child = sp,
        };
        if (!selected)
        {
            row.MouseEnter += (_, _) => row.Background = RowHover;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        }
        return row;
    }

    private static UIElement LetterGlyph(Geometry glyph, Color bg) => new Border
    {
        CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(bg), Width = 26, Height = 26,
        Child = new Path { Data = glyph, Fill = Brushes.White, Width = 14, Height = 14, Stretch = Stretch.Uniform },
    };

    private static Border SheetButton(string text, Brush bg, Action click)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(10), Background = bg, Height = 32, Cursor = Cursors.Hand,
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    /// <summary>Four equal columns.</summary>
    private sealed class UniformGrid4
    {
        public Grid Grid { get; } = new();
        public void Add(UIElement el)
        {
            Grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(el, Grid.ColumnDefinitions.Count - 1);
            Grid.Children.Add(el);
        }
    }

    // ==================================================================
    // Helpers
    // ==================================================================

    private static void Spring(ScaleTransform s, double to)
    {
        var a = new DoubleAnimation(to, Ms(220)) { EasingFunction = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Geometry G(string d)
    {
        var g = Geometry.Parse(d);
        g.Freeze();
        return g;
    }

    private static readonly Geometry AddGlyph = G("M 9,2 V 16 M 2,9 H 16");
    private static readonly Geometry PencilGlyph = G("M 3,15 L 3.6,12 L 12,3.6 L 14.4,6 L 6,14.4 Z M 10.5,5.1 L 12.9,7.5");
    private static readonly Geometry CheckGlyph = G("M 3,9.5 L 7.2,13.5 L 15,4.5");
    private static readonly Geometry LockGlyph = G("M 4,10 H 16 V 20 H 4 Z M 6.5,10 V 7 C 6.5,4.5 8,3 10,3 C 12,3 13.5,4.5 13.5,7 V 10 H 11.8 V 7 C 11.8,5.6 11.1,4.8 10,4.8 C 8.9,4.8 8.2,5.6 8.2,7 V 10 Z");
    private static readonly Geometry FileGlyph = G("M 3,1 H 10 L 14,5 V 17 H 3 Z");
    private static readonly Geometry FolderGlyph = G("M 1,4 H 6 L 8,6 H 17 V 15 H 1 Z");

    // ── interop ───────────────────────────────────────────────────────────

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
