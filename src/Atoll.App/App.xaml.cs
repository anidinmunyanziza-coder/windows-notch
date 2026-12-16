using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Atoll.Core.Contracts;
using Atoll.Core.Infrastructure;
using Atoll.Core.Models;
using Atoll.Core.ViewModels;
using Atoll.Services.Media;
using Atoll.Services.Productivity;
using Atoll.Services.Productivity.Clipboard;
using Atoll.Services.Settings;
using Atoll.Services.SystemMonitoring;
using Atoll.Platform.Windows.Input;
using Atoll.Platform.Windows.Interop;
using Atoll.Platform.Windows.Shell;
using Atoll.Platform.Windows.Windowing;
using Atoll.UI;
using Atoll.UI.Settings;

namespace Atoll.App;

public partial class App : Application
{
    private static readonly string _mutexName = "Local\\Ebullioscopic.Atoll.SingleInstance";
    private static Mutex? _singleInstanceMutex;
    private static SettingsWindow? _settingsWindow;

    private IHost? _host;

    public IHost? Host => _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Tray/notch app: closing a window must not terminate the process.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // After a self-update the new exe waits for the old one to quit.
        AppUpdater.WaitForPreviousInstance(e.Args);

        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, _mutexName, out createdNew);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WARN] could not create single-instance mutex: {ex.Message}");
            createdNew = true;
        }

        if (!createdNew)
        {
            Current.Shutdown();
            return;
        }

        _host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<ILogger>(sp => new ConsoleLogger(LogLevel.Info));
                services.AddSingleton<ISettingsService, JsonSettingsService>();
                services.AddSingleton<IMediaService, MediaService>();
                services.AddSingleton<ISystemMetricsService, SystemMetricsService>();
                services.AddSingleton<ITimerService, TimerService>();
                services.AddSingleton<IClipboardService, ClipboardService>();
                services.AddSingleton<IShelfService, Atoll.Services.Productivity.ShelfService>();
                services.AddSingleton<INotesService>(_ => new Atoll.Services.Productivity.NotesService());
                services.AddSingleton<Atoll.Core.Media.ILyricsService>(_ => new Atoll.Services.Media.LyricsService());
                services.AddSingleton<IAssistantService>(sp =>
                    new Atoll.Services.Assistant.OpenRouterAssistantService(sp.GetRequiredService<ISettingsService>()));
                services.AddSingleton<Atoll.Core.Usage.ILlmUsageService>(sp =>
                    new Atoll.Services.Usage.LlmUsageService(sp.GetRequiredService<ISettingsService>()));
                services.AddSingleton<IWindowService, WindowService>();
                services.AddSingleton<IShortcutService, ShortcutService>();
                services.AddSingleton<ITrayService>(sp =>
                    new TrayService(() => BuildTrayMenu(sp), sp.GetRequiredService<ILogger>()));
                services.AddSingleton<ShellViewModel>(sp =>
                {
                    var windowService = sp.GetRequiredService<IWindowService>();
                    var shell = new ShellViewModel(
                        sp.GetRequiredService<ISettingsService>(),
                        windowService,
                        sp.GetRequiredService<IMediaService>(),
                        sp.GetRequiredService<ISystemMetricsService>(),
                        sp.GetRequiredService<ITimerService>(),
                        sp.GetRequiredService<IClipboardService>(),
                        sp.GetRequiredService<IShelfService>(),
                        sp.GetRequiredService<INotesService>(),
                        sp.GetRequiredService<Atoll.Core.Media.ILyricsService>(),
                        sp.GetRequiredService<Atoll.Core.Usage.ILlmUsageService>(),
                        sp.GetRequiredService<ILogger>());
                    if (windowService is WindowService ws)
                        ws.Shell = shell;
                    return shell;
                });
                services.AddSingleton<Atoll.UI.MainWindow>();
            })
            .Build();

        // Expose services for cross-project access without circular references.
        Core.Contracts.ServiceLocator.Services = _host.Services;

        _host.Start();

        // Start background media monitoring (translated from MusicManager initialization).
        var mediaService = _host.Services.GetRequiredService<IMediaService>();
        _ = mediaService.StartMonitoringAsync();

        // Start system metrics polling (translated from StatsManager).
        var metricsService = _host.Services.GetRequiredService<ISystemMetricsService>();
        _ = metricsService.StartMonitoringAsync();

        // Start clipboard monitoring (translated from ClipboardManager).
        // Apply the original Defaults (clipboardHistorySize /
        // persistClipboardHistory / enableClipboardManager) and keep them live
        // when the settings window changes them.
        var clipboardService = _host.Services.GetRequiredService<IClipboardService>();
        var settingsService = _host.Services.GetRequiredService<ISettingsService>();
        ConfigureClipboard(clipboardService, settingsService);

        // These tabs default to off in the original but are on in this port; store
        // that explicitly (unless the user chose) so the settings window, which
        // falls back to the original's defaults, shows what the notch shows.
        foreach (var key in new[] { "enableStatsFeature", "enableNotes", "enableLyrics", "enableLLMUsageFeature", "showNotHumanFace" })
            if (!settingsService.Contains(key))
                settingsService.Set(key, true);

        var shell = _host.Services.GetRequiredService<ShellViewModel>();
        shell.OpenSettingsRequested += () => ShowSettingsWindow(_host!.Services);
        var mainWindow = _host.Services.GetRequiredService<Atoll.UI.MainWindow>();
        mainWindow.DataContext = shell;

        // The original is a menu-bar app: no control panel opens on launch.
        // Keep a diagnostic window behind a flag for development/testing.
        if (e.Args.Contains("--control-panel"))
            mainWindow.Show();

        if (e.Args.Contains("--settings"))
            ShowSettingsWindow(_host.Services);

        WireShortcuts(_host.Services, shell);
        WireClaps(settingsService, _host.Services.GetRequiredService<ILogger>());
        WireTray(_host.Services, shell);
        WireUpdates(settingsService);
        WireDock(settingsService, _host.Services.GetRequiredService<ILogger>());
        WireExtras(_host.Services);
    }

    // ------------------------------------------------------------------
    // Side shortcut dock
    // ------------------------------------------------------------------

    private static ShortcutDockWindow? _dock;
    private static ShortcutStore? _shortcuts;

    private static void WireDock(ISettingsService settings, ILogger logger)
    {
        void Apply()
        {
            _dock?.Close();
            _dock = null;
            if (!settings.Get("enableShortcutDock", true)) return;
            if (_shortcuts is null)
            {
                _shortcuts = new ShortcutStore();
                _shortcuts.Load();
            }
            _dock = new ShortcutDockWindow(_shortcuts,
                right: settings.Get("dockSide", "right") != "left",
                glass: settings.Get("dockLook", "glass") != "black",
                logger);
            _dock.Show();
        }

        Apply();
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key is "enableShortcutDock" or "dockSide" or "dockLook")
                Current.Dispatcher.BeginInvoke(Apply);
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Current.Dispatcher.BeginInvoke(Apply);
        Current.Exit += (_, _) => _dock?.Close();
    }

    // ------------------------------------------------------------------
    // Updates: GitHub Releases, checked at startup and every 6 hours
    // ------------------------------------------------------------------

    private static System.Windows.Threading.DispatcherTimer? _updateTimer;

    private static void WireUpdates(ISettingsService settings)
    {
        AppUpdater.CleanupOld();
        if (!AppUpdater.CanSelfUpdate) return; // dev builds don't update themselves

        _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            if (settings.Get("autoCheckUpdates", true) && AppUpdater.Shared.Pending is null)
                await AppUpdater.Shared.CheckAsync(manual: false);
        };
        _updateTimer.Start();
    }

    // ------------------------------------------------------------------
    // Clipboard (macOS ClipboardManager)
    // ------------------------------------------------------------------

    private static void ConfigureClipboard(
        IClipboardService clipboard, ISettingsService settings)
    {
        clipboard.MaxHistorySize = Math.Max(1, settings.Get("clipboardHistorySize", 3));
        clipboard.PersistHistory = settings.Get("persistClipboardHistory", true);

        settings.SettingChanged += (_, e) =>
        {
            switch (e.Key)
            {
                case "clipboardHistorySize":
                    clipboard.MaxHistorySize = Math.Max(1, Convert.ToInt32(e.NewValue ?? 3));
                    break;

                case "persistClipboardHistory":
                    clipboard.PersistHistory = e.NewValue is bool persist ? persist : true;
                    break;

                case "enableClipboardManager":
                    if (e.NewValue is bool enabled)
                    {
                        if (enabled) _ = clipboard.StartMonitoringAsync();
                        else _ = clipboard.StopMonitoringAsync();
                    }
                    break;
            }
        };

        if (settings.Get("enableClipboardManager", true))
            _ = clipboard.StartMonitoringAsync();
    }

    // ------------------------------------------------------------------
    // Tray icon (macOS MenuBarExtra)
    // ------------------------------------------------------------------

    private static void WireTray(IServiceProvider services, ShellViewModel shell)
    {
        var tray = services.GetRequiredService<ITrayService>();
        var settings = services.GetRequiredService<ISettingsService>();

        tray.ToolTip = "Atoll";
        tray.LeftClicked += (_, _) =>
        {
            // MenuBarExtra click on macOS opens the menu; on Windows the
            // notch itself is the primary surface, so toggle it.
            shell.ToggleNotchOpen(autoCloseAfter: null);
        };

        // MenuBarExtra(isInserted:) is bound to Defaults[.menubarIcon].
        tray.Visible = settings.Get("menubarIcon", true);
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key != "menubarIcon") return;
            tray.Visible = e.NewValue is bool visible ? visible : true;
        };
    }

    private static ContextMenu BuildTrayMenu(IServiceProvider services)
    {
        var menu = new ContextMenu();

        var settings = new MenuItem { Header = "Settings…" };
        settings.Click += (_, _) => ShowSettingsWindow(services);
        menu.Items.Add(settings);

        var pending = AppUpdater.Shared.Pending;
        var updates = new MenuItem
        {
            Header = pending is not null ? $"Install Update {pending.Version.ToString(3)}" : "Check for Updates",
        };
        updates.Click += async (_, _) =>
        {
            if (!AppUpdater.CanSelfUpdate) { AppUpdater.OpenReleasesPage(); return; }
            if (AppUpdater.Shared.Pending is not null || await AppUpdater.Shared.CheckAsync(manual: true) is not null)
                await AppUpdater.Shared.InstallAsync();
        };
        menu.Items.Add(updates);

        menu.Items.Add(new Separator());

        var restart = new MenuItem { Header = "Restart Atoll" };
        restart.Click += (_, _) =>
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                try
                {
                    // The new copy waits for this one to exit, or it would find it
                    // still running and quit (single instance).
                    Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[WARN] restart failed: {ex.Message}");
                }
            }
            Current.Shutdown();
        };
        menu.Items.Add(restart);

        var quit = new MenuItem { Header = "Quit" };
        quit.Click += (_, _) => Current.Shutdown();
        menu.Items.Add(quit);

        return menu;
    }

    private static void ShowSettingsWindow(IServiceProvider services)
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(services.GetRequiredService<ISettingsService>());
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    // ------------------------------------------------------------------
    // Clap actions: one or two claps open what the user picked in Settings
    // ------------------------------------------------------------------

    private static ClapDetector? _claps;

    private static void WireClaps(ISettingsService settings, ILogger logger)
    {
        void Apply()
        {
            var on = settings.Get("enableClapDetection", false);
            if (on && _claps is null)
            {
                var claps = new ClapDetector();
                claps.Clapped += n =>
                {
                    logger.LogInfo($"Clap x{n}");
                    Atoll.Platform.Windows.Windowing.BuddySignals.React(Atoll.Platform.Windows.Windowing.BuddyReaction.Clap);
                    var key = n switch { 1 => "clapOneAction", 2 => "clapTwoAction", _ => null };
                    if (key is not null) RunClapAction(settings.Get(key, key == "clapOneAction" ? "browser" : ""), logger);
                };
                if (claps.Start()) _claps = claps;
                else logger.LogWarn("Clap detection: no microphone could be opened");
            }
            else if (!on && _claps is not null)
            {
                _claps.Dispose();
                _claps = null;
            }
            if (_claps is not null)
                _claps.Sensitivity = settings.Get("clapSensitivity", 50.0) / 100.0;
        }

        Apply();
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key is "enableClapDetection" or "clapSensitivity")
                Current.Dispatcher.BeginInvoke(Apply);
        };
        Current.Exit += (_, _) => _claps?.Dispose();
    }

    /// <summary>"browser" opens the default browser; anything else (an app,
    /// shortcut, file or URL) goes to the shell as-is. Empty does nothing.</summary>
    private static void RunClapAction(string action, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(action)) return;
        var target = action == "browser" ? DefaultBrowserPath() ?? "https://www.google.com" : action;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            logger.LogWarn($"Clap action '{target}' failed: {ex.Message}");
        }
    }

    private static string? DefaultBrowserPath()
    {
        try
        {
            using var choice = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is not string progId) return null;
            using var command = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
            var line = (command?.GetValue(null) as string)?.Trim();
            if (string.IsNullOrEmpty(line)) return null;
            var exe = line.StartsWith('"') ? line[1..line.IndexOf('"', 1)] : line.Split(' ')[0];
            return System.IO.File.Exists(exe) ? exe : null;
        }
        catch
        {
            return null;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WARN] could not open {url}: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // Global shortcuts (macOS KeyboardShortcuts)
    // ------------------------------------------------------------------

    private static void WireShortcuts(IServiceProvider services, ShellViewModel shell)
    {
        var shortcuts = services.GetRequiredService<IShortcutService>();
        var settings = services.GetRequiredService<ISettingsService>();
        var timerService = services.GetRequiredService<ITimerService>();

        bool Enabled() => settings.Get("enableShortcuts", true);

        void Register(Shortcut shortcut, Action handler)
        {
            try
            {
                _ = shortcuts.RegisterAsync(shortcut, handler);
            }
            catch (Exception ex)
            {
                // A combination may already be owned by another app; keep
                // starting up rather than failing the whole application.
                Console.WriteLine($"[WARN] hotkey {shortcut.Name} unavailable: {ex.Message}");
            }
        }

        // toggleNotchOpen: ⌘⇧I on macOS → Ctrl+Shift+I.
        Register(
            new Shortcut
            {
                Name = "toggleNotchOpen",
                Key = Key.I,
                Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                Description = "Toggle Notch Open",
            },
            () =>
            {
                if (!Enabled()) return;
                var displayId = DisplayUnderCursor(services);
                shell.ToggleNotchOpen(displayId, TimeSpan.FromSeconds(3));
            });

        // clipboardHistoryPanel: ⌘⇧V on macOS → Ctrl+Shift+V.
        // Separate-tab display mode: open the notch on the Clipboard tab,
        // or close it when the Clipboard tab is already showing.
        Register(
            new Shortcut
            {
                Name = "clipboardHistoryPanel",
                Key = Key.V,
                Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                Description = "Clipboard History",
            },
            () =>
            {
                if (!Enabled() || !settings.Get("enableClipboardManager", true)) return;

                var clipboard = services.GetRequiredService<IClipboardService>();
                if (!clipboard.IsMonitoring)
                    _ = clipboard.StartMonitoringAsync();

                if (shell.CurrentView == NotchView.Clipboard &&
                    shell.Notches.Any(n => n.State == NotchState.Open))
                {
                    shell.CloseAllNotches();
                }
                else
                {
                    shell.CancelNotchAutoClose();
                    shell.SwitchTab(NotchView.Clipboard);
                }
            });

        // AI assistant: Ctrl+Shift+Space drops the assistant pill out of the
        // notch on the display under the cursor (press again or Esc to dismiss).
        Atoll.Platform.Windows.Windowing.AssistantWindow? assistant = null;
        Register(
            new Shortcut
            {
                Name = "assistant",
                Key = Key.Space,
                Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                Description = "AI Assistant",
            },
            () =>
            {
                if (!Enabled() || !settings.Get("enableAssistant", true)) return;
                assistant ??= new Atoll.Platform.Windows.Windowing.AssistantWindow(
                    services.GetRequiredService<IAssistantService>());
                var windows = services.GetRequiredService<IWindowService>() as WindowService;
                assistant.Toggle(windows?.GetNotchAnchor(DisplayUnderCursor(services)));
            });

        // startDemoTimer: ⌘⇧T on macOS → Ctrl+Shift+T.
        // Original: TimerManager.startDemoTimer(duration: 300).
        Register(
            new Shortcut
            {
                Name = "startDemoTimer",
                Key = Key.T,
                Modifiers = ModifierKeys.Control | ModifierKeys.Shift,
                Description = "Start Demo Timer",
            },
            () =>
            {
                if (!Enabled() || !settings.Get("enableTimerFeature", true)) return;
                _ = timerService.StartAsync(TimeSpan.FromSeconds(300), "Demo Timer");
                shell.SwitchTab(NotchView.Timer);
            });
    }

    private static string? DisplayUnderCursor(IServiceProvider services)
    {
        if (!CursorPosition.TryGet(out var x, out var y)) return null;

        var windows = services.GetRequiredService<IWindowService>();
        foreach (var display in windows.Displays)
        {
            var b = display.Bounds;
            if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom)
                return display.Id;
        }
        return null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        // Synchronous on purpose: an await here resumes on the dispatcher that is
        // shutting down, so the rest never ran and the process lingered (seen
        // after "Restart Atoll": the old copy stayed alive next to the new one).
        if (_host is not null)
        {
            try { Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(3))).Wait(TimeSpan.FromSeconds(4)); }
            catch { /* best effort */ }
            try { _host.Dispose(); } catch { }
        }
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* not owned */ }
        _singleInstanceMutex?.Dispose();
        // Hooks and helper threads must not keep a closed app alive.
        Environment.Exit(e.ApplicationExitCode);
    }
}
