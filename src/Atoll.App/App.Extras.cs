using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Atoll.Core.Contracts;
using Atoll.Platform.Windows.Interop;
using Atoll.Platform.Windows.Windowing;

namespace Atoll.App;

/// <summary>Mac-style extras around the notch: the screenshot thumbnail,
/// Quick Look, Live Text, hot corners and the weather widget.</summary>
public partial class App
{
    private static ScreenshotWatcher? _screenshots;

    private static IServiceProvider? _services;

    private static void WireExtras(IServiceProvider services)
    {
        _services = services;
        var settings = services.GetRequiredService<ISettingsService>();
        var logger = services.GetRequiredService<ILogger>();

        NotchAnchor? Anchor() =>
            (services.GetRequiredService<IWindowService>() as WindowService)?.GetNotchAnchor(DisplayUnderCursor(services));

        // Screenshot thumbnail: drops out of the notch after a screenshot.
        _screenshots = new ScreenshotWatcher(Current.Dispatcher);
        _screenshots.Captured += path =>
        {
            if (!settings.Get("showScreenshotThumbnail", true) || Anchor() is not { } anchor) return;
            logger.LogInfo($"Screenshot: {System.IO.Path.GetFileName(path)}");
            var drop = NotchDropWindow.Shared;
            drop.Present(anchor, "screenshot",
                DropCards.Screenshot(path, () => drop.Dismiss("screenshot"), logger),
                width: 340, autoClose: TimeSpan.FromSeconds(6), track: Anchor);
        };
        Current.Exit += (_, _) => _screenshots?.Dispose();

        WireNotifications(settings, logger, Anchor);

        // Live Text: Ctrl+Alt+T (Win+Shift+T is taken by the taskbar), drag over any text on screen to copy it.
        try
        {
            _ = services.GetRequiredService<IShortcutService>().RegisterAsync(new Shortcut
            {
                Name = "liveText",
                Key = Key.T,
                Modifiers = ModifierKeys.Control | ModifierKeys.Alt,
                Description = "Live Text",
            }, () =>
            {
                if (!settings.Get("enableLiveText", true)) return;
                Current.Dispatcher.BeginInvoke(() => LiveTextOverlay.Start(logger));
            });
        }
        catch (Exception ex) { logger.LogWarn($"Live Text hotkey unavailable: {ex.Message}"); }

        // Screen recording: Ctrl+Alt+R starts recording the screen under the pointer; again stops it.
        try
        {
            _ = services.GetRequiredService<IShortcutService>().RegisterAsync(new Shortcut
            {
                Name = "screenRecord",
                Key = Key.R,
                Modifiers = ModifierKeys.Control | ModifierKeys.Alt,
                Description = "Record screen",
            }, () =>
            {
                if (!settings.Get("enableScreenRecording", true) && !ScreenRecorder.Shared.IsRecording) return;
                Current.Dispatcher.BeginInvoke(ScreenRecorder.Shared.Toggle);
            });
        }
        catch (Exception ex) { logger.LogWarn($"Record hotkey unavailable: {ex.Message}"); }
        ScreenRecorder.Shared.Stopped += (path, error) =>
            logger.LogInfo(path is not null ? $"Recording saved: {path}" : $"Recording failed: {error}");
        Current.Exit += (_, _) => ScreenRecorder.Shared.Stop();

        // Control Center: Ctrl+Alt+C.
        try
        {
            _ = services.GetRequiredService<IShortcutService>().RegisterAsync(new Shortcut
            {
                Name = "controlCenter",
                Key = Key.C,
                Modifiers = ModifierKeys.Control | ModifierKeys.Alt,
                Description = "Control Center",
            }, () => Current.Dispatcher.BeginInvoke(() => OpenControlCenter(services)));
        }
        catch (Exception ex) { logger.LogWarn($"Control Center hotkey unavailable: {ex.Message}"); }

        WireTools(services, settings, logger, Anchor);
        WireSpotlight(services, settings, logger);
        WireWeather(settings, logger);
        WireLiveActivities(settings, logger);
        WireHotCorners(settings, logger);
    }

    // ------------------------------------------------------------------
    // Notifications: each new one drops out of the notch, then goes back
    // ------------------------------------------------------------------

    private static NotificationWatcher? _notifications;

    /// <summary>"Screenshot copied to clipboard" and the like, from Snipping Tool or
    /// Game Bar: the screenshot preview already covers these.</summary>
    internal static bool IsScreenshotNotice(NotificationInfo n)
    {
        var id = n.AppId ?? "";
        if (id.Contains("ScreenSketch", StringComparison.OrdinalIgnoreCase)
            || id.Contains("SnippingTool", StringComparison.OrdinalIgnoreCase)
            || n.App.Contains("Snipping Tool", StringComparison.OrdinalIgnoreCase))
            return true;
        var text = n.Title + " " + n.Body;
        return (id.Contains("XboxGamingOverlay", StringComparison.OrdinalIgnoreCase) || n.App.Contains("Game Bar", StringComparison.OrdinalIgnoreCase))
            && (text.Contains("screenshot", StringComparison.OrdinalIgnoreCase) || text.Contains("captured", StringComparison.OrdinalIgnoreCase));
    }

    private static void WireNotifications(ISettingsService settings, ILogger logger, Func<NotchAnchor?> anchor)
    {
        var queue = new System.Collections.Generic.Queue<NotificationInfo>();
        var showing = false;

        void Next()
        {
            if (queue.Count == 0 || anchor() is not { } a) { showing = false; return; }
            showing = true;
            // Never cover a screenshot preview: wait until it goes back in.
            if (NotchDropWindow.Shared.CurrentKey == "screenshot")
            {
                var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                wait.Tick += (_, _) => { wait.Stop(); Next(); };
                wait.Start();
                return;
            }
            var n = queue.Dequeue();
            var drop = NotchDropWindow.Shared;
            drop.Present(a, "notification:" + n.Id,
                DropCards.Notification(n,
                    open: () =>
                    {
                        if (n.AppId is null) return;
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($@"shell:AppsFolder\{n.AppId}") { UseShellExecute = true }); }
                        catch (Exception ex) { logger.LogWarn($"Notification: {ex.Message}"); }
                    },
                    dismiss: () => drop.Dismiss("notification:" + n.Id)),
                width: 380, autoClose: TimeSpan.FromSeconds(5),
                onClosed: () => Current.Dispatcher.BeginInvoke(Next), track: anchor);
        }

        async void Apply()
        {
            var on = settings.Get("showNotificationsInNotch", true);
            if (!on) { _notifications?.Stop(); return; }
            if (_notifications is null)
            {
                _notifications = new NotificationWatcher();
                _notifications.Arrived += n =>
                {
                    if (!settings.Get("showNotificationsInNotch", true)) return;
                    if (FocusMonitor.Shared.IsOn) { logger.LogDebug($"Notification from {n.App} held back: Do Not Disturb"); return; }
                    if (settings.Get("showScreenshotThumbnail", true) && IsScreenshotNotice(n))
                    {
                        logger.LogDebug($"Notification from {n.App} skipped: the screenshot preview shows instead");
                        return;
                    }
                    logger.LogInfo($"Notification from {n.App}");
                    if (queue.Count < 3) queue.Enqueue(n);
                    if (!showing) Next();
                };
            }
            if (!await _notifications.StartAsync()) logger.LogWarn($"Notifications: {_notifications.Status}");
        }

        Apply();
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key == "showNotificationsInNotch") Current.Dispatcher.BeginInvoke(Apply);
        };
        Current.Exit += (_, _) => _notifications?.Dispose();
    }

    // ------------------------------------------------------------------
    // Spotlight
    // ------------------------------------------------------------------

    private static void WireSpotlight(IServiceProvider services, ISettingsService settings, ILogger logger)
    {
        var shortcuts = services.GetRequiredService<IShortcutService>();
        void Register()
        {
            var ctrlAlt = settings.Get("spotlightHotkey", "alt-space") == "ctrl-alt-space";
            try
            {
                _ = shortcuts.RegisterAsync(new Shortcut
                {
                    Name = "spotlight",
                    Key = Key.Space,
                    Modifiers = ctrlAlt ? ModifierKeys.Control | ModifierKeys.Alt : ModifierKeys.Alt,
                    Description = "Spotlight",
                }, () => Current.Dispatcher.BeginInvoke(() =>
                {
                    if (settings.Get("enableSpotlight", true))
                        SpotlightWindow.Toggle(settings.Get("spotlightLook", "glass") != "black", logger);
                }));
            }
            catch (Exception ex) { logger.LogWarn($"Spotlight hotkey unavailable: {ex.Message}"); }
        }
        Register();
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key == "spotlightHotkey") Current.Dispatcher.BeginInvoke(Register);
        };
    }

    public static void OpenControlCenter(IServiceProvider services)
    {
        var settings = services.GetRequiredService<ISettingsService>();
        if (!settings.Get("enableControlCenter", true)) return;
        var logger = services.GetRequiredService<ILogger>();
        ControlCenterWindow.Toggle(
            services.GetService<IMediaService>(),
            () => (services.GetRequiredService<IWindowService>() as WindowService)?.FirstNotch,
            () => LiveTextOverlay.Start(logger),
            glass: settings.Get("controlCenterLook", "glass") != "black",
            logger);
    }

    // ------------------------------------------------------------------
    // Weather and world clocks widget
    // ------------------------------------------------------------------

    private static WeatherWidget? _weather;

    private static void WireWeather(ISettingsService settings, ILogger logger)
    {
        void Apply()
        {
            _weather?.Close();
            _weather = null;
            if (!settings.Get("enableWeatherWidget", true)) return;
            var clocks = settings.Get("worldClocks", "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Point? pos = settings.Contains("weatherX")
                ? new Point(settings.Get("weatherX", 0.0), settings.Get("weatherY", 0.0))
                : null;
            _weather = new WeatherWidget(settings.Get("weatherCity", ""), settings.Get("weatherUnits", "c") == "f",
                clocks, pos, glass: settings.Get("widgetLook", "glass") != "black", logger,
                moved: p => { settings.Set("weatherX", p.X); settings.Set("weatherY", p.Y); _ = settings.SaveAsync(); });
            _weather.Show();
        }

        Apply();
        // Typing in the City box changes the setting per keystroke; wait for a pause.
        var debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        debounce.Tick += (_, _) => { debounce.Stop(); Apply(); };
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key is "enableWeatherWidget" or "weatherCity" or "weatherUnits" or "worldClocks" or "widgetLook")
                Current.Dispatcher.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
        };
        Current.Exit += (_, _) => _weather?.Close();
    }

    // ------------------------------------------------------------------
    // Live Activities: scores and a flight, floating on top
    // ------------------------------------------------------------------

    private static LiveActivitiesWindow? _live;

    private static void WireLiveActivities(ISettingsService settings, ILogger logger)
    {
        void Apply()
        {
            _live?.Close();
            _live = null;
            var teams = settings.Get("liveTeams", "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var flight = settings.Get("liveFlight", "").Trim();
            if (!settings.Get("enableLiveActivities", true) || (teams.Length == 0 && flight.Length == 0)) return;
            Point? pos = settings.Contains("liveX") ? new Point(settings.Get("liveX", 0.0), settings.Get("liveY", 0.0)) : null;
            _live = new LiveActivitiesWindow(teams, flight, pos, glass: settings.Get("liveLook", "glass") != "black", logger,
                moved: p => { settings.Set("liveX", p.X); settings.Set("liveY", p.Y); _ = settings.SaveAsync(); });
            _live.Start();
        }

        Apply();
        var debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        debounce.Tick += (_, _) => { debounce.Stop(); Apply(); };
        settings.SettingChanged += (_, e) =>
        {
            if (e.Key is "enableLiveActivities" or "liveTeams" or "liveFlight" or "liveLook")
                Current.Dispatcher.BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
        };
        Current.Exit += (_, _) => _live?.Close();
    }

    // ------------------------------------------------------------------
    // Hot corners
    // ------------------------------------------------------------------

    private static HotCorners? _corners;

    private static void WireHotCorners(ISettingsService settings, ILogger logger)
    {
        _corners = new HotCorners(
            c => !settings.Get("enableHotCorners", true) ? "none" : c switch
            {
                Corner.TopLeft => settings.Get("hotCornerTopLeft", "taskview"),
                Corner.TopRight => settings.Get("hotCornerTopRight", "none"),
                Corner.BottomLeft => settings.Get("hotCornerBottomLeft", "none"),
                _ => settings.Get("hotCornerBottomRight", "none"),
            },
            (c, action) =>
            {
                logger.LogInfo($"Hot corner {c}: {action}");
                var spot = c switch
                {
                    Corner.TopLeft => HudSpot.TopLeft,
                    Corner.TopRight => HudSpot.TopRight,
                    Corner.BottomLeft => HudSpot.BottomLeft,
                    _ => HudSpot.BottomRight,
                };
                // Show the label first; locking or turning the screen off would hide it anyway.
                if (action is not ("lock" or "screenoff" or "screensaver"))
                    HudToast.Shared.Show(HotCorners.Label(action), null, null, Colors.White, spot, seconds: 1.1);
                if (action == "livetext") LiveTextOverlay.Start(logger);
                else if (action == "controlcenter") OpenControlCenter(_services!);
                else if (action == "launchpad") LaunchpadWindow.Toggle(settings.Get("launchpadLook", "glass") != "black", logger);
                else if (action == "record") ScreenRecorder.Shared.Toggle();
                else HotCorners.RunBuiltIn(action);
            });
        Current.Exit += (_, _) => _corners?.Dispose();
    }
}
