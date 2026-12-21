using System.Collections.Generic;
using System.Windows.Media;

namespace Atoll.UI.Settings;

public enum SettingKind { Toggle, Slider, Choice, Text, App }

public sealed record SettingOption(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row. <paramref name="Default"/> must match the fallback the
/// code that reads <paramref name="Key"/> uses, so an untouched row shows what
/// the notch actually does. <paramref name="DependsOn"/> greys the row out
/// while that toggle is off.</summary>
public sealed record SettingItem(
    string Key, string Label, string? Hint, SettingKind Kind, object Default,
    double Min = 0, double Max = 0, double Step = 1, string Unit = "", bool Integer = false,
    IReadOnlyList<SettingOption>? Options = null, string? DependsOn = null);

public sealed record SettingGroup(string? Header, IReadOnlyList<SettingItem> Items);

public sealed record SettingsPage(string Title, string Glyph, Color Tint, string Subtitle,
    IReadOnlyList<SettingGroup> Groups);

/// <summary>
/// Every setting the Windows notch reads, and nothing else. Keys the original
/// macOS app had but this port never reads are deliberately absent.
/// </summary>
public static class SettingsCatalog
{
    private static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SettingItem Toggle(string key, string label, bool def, string? hint = null, string? dependsOn = null)
        => new(key, label, hint, SettingKind.Toggle, def, DependsOn: dependsOn);

    private static SettingItem Slider(string key, string label, double def, double min, double max, double step,
        string unit, string? hint = null, string? dependsOn = null, bool integer = false)
        => new(key, label, hint, SettingKind.Slider, def, min, max, step, unit, integer, DependsOn: dependsOn);

    private static SettingItem Choice(string key, string label, string def, SettingOption[] options,
        string? hint = null, string? dependsOn = null)
        => new(key, label, hint, SettingKind.Choice, def, Options: options, DependsOn: dependsOn);

    private static readonly SettingOption[] CornerActions =
    {
        new("none", "Nothing"),
        new("taskview", "Task view"),
        new("desktop", "Show desktop"),
        new("notifications", "Notifications"),
        new("start", "Start menu"),
        new("livetext", "Live Text"),
        new("controlcenter", "Control Center"),
        new("launchpad", "Launchpad"),
        new("record", "Start or stop recording"),
        new("lock", "Lock screen"),
        new("screensaver", "Screen saver"),
        new("screenoff", "Turn screen off"),
    };

    private static SettingGroup Group(string? header, params SettingItem[] items) => new(header, items);

    public static IReadOnlyList<SettingsPage> Pages { get; } = new[]
    {
        new SettingsPage("General", "", C(0x8E8E93), "Startup, tray and shortcuts.", new[]
        {
            Group(null,
                Toggle("menubarIcon", "Show tray icon", true, "Atoll's icon in the taskbar's notification area."),
                Toggle("enableShortcuts", "Keyboard shortcuts", true,
                    "Ctrl+Shift+I opens the notch, Ctrl+Shift+V clipboard, Ctrl+Shift+Space assistant, Ctrl+Shift+T timer."),
                Toggle("enableShadow", "Notch shadow", true, "Soft shadow under the open notch."),
                Toggle("autoCheckUpdates", "Check for updates", true,
                    "Looks for a new version on GitHub at startup and every 6 hours. It installs only when you click the notice.")),
        }),

        new SettingsPage("Notch", "", C(0x0A84FF), "How the notch opens and how big it is. Drag the notch to move it to another screen edge.", new[]
        {
            Group("Opening",
                Toggle("openNotchOnHover", "Open on hover", true, "Otherwise click the notch to open it."),
                Slider("minimumHoverDuration", "Hover delay", 0.3, 0, 1.5, 0.05, "s",
                    "How long the pointer rests on the notch before it opens.", dependsOn: "openNotchOnHover")),
            Group("Size",
                Slider("closedNotchWidth", "Closed width", 170, 120, 400, 2, "px"),
                Slider("openNotchWidth", "Open width", 420, 380, 900, 4, "px"),
                Slider("nonNotchHeight", "Closed height", 32, 24, 48, 1, "px")),
        }),

        new SettingsPage("Live Activities", "", C(0xFF9F0A), "What the closed notch shows.", new[]
        {
            Group(null,
                Toggle("showNotHumanFace", "Idle face", true, "A little face lives in the notch when nothing is playing."),
                Choice("buddyLook", "Look", "classic", new[]
                {
                    new SettingOption("classic", "Classic"),
                    new SettingOption("cat", "Cat"),
                    new SettingOption("robot", "Robot"),
                    new SettingOption("bear", "Bear"),
                }, dependsOn: "showNotHumanFace"),
                Toggle("enableLyrics", "Live lyrics", true, "Synced lyrics in a capsule beside the notch while music plays.")),
            Group("System HUD",
                Toggle("enableSystemHUD", "Volume and brightness", true, "Replaces the Windows volume and brightness pop-ups."),
                Toggle("showProgressPercentages", "Show percentages", true, dependsOn: "enableSystemHUD"),
                Toggle("useColorCodedVolumeDisplay", "Colour-coded volume", true, dependsOn: "enableSystemHUD"),
                Toggle("useColorCodedBatteryDisplay", "Colour-coded battery", true),
                Toggle("showBluetoothDeviceConnections", "Bluetooth connections", true,
                    "Shows headphones and their battery when they connect.")),
            Group("Indicators",
                Toggle("enableCameraDetection", "Camera in use", true),
                Toggle("enableMicrophoneDetection", "Microphone in use", true),
                Toggle("enableCapsLockIndicator", "Caps Lock", true),
                Toggle("showCapsLockLabel", "Caps Lock label", false, "Adds the words “Caps Lock” next to the icon.",
                    dependsOn: "enableCapsLockIndicator")),
            Group("Notices",
                Toggle("showDownloadNotices", "Finished downloads", true, "Shows the file name when a download in your Downloads folder finishes."),
                Toggle("showNetworkNotices", "Network changes", true, "Wi-Fi or Ethernet connected, offline, and VPN on or off."),
                Toggle("showFocusNotices", "Do not disturb", true, "Shows when Do not disturb or Focus turns on or off."),
                Toggle("showNotificationsInNotch", "Notifications", true,
                    "New Windows notifications drop out of the notch. Hidden while Do Not Disturb is on."),
                Toggle("showScreenshotThumbnail", "Screenshot preview", true,
                    "After a screenshot, a thumbnail drops out of the notch. Drag it into any app, or click to open.")),
        }),

        new SettingsPage("Dock", "\uE71D", C(0x64D2FF), "Shortcuts on the side of the screen. Hover the thin tab on the edge to open it.", new[]
        {
            Group(null,
                Toggle("enableShortcutDock", "Shortcut dock", true, "Apps, websites, files and system tools one click away. Drop files or links on it to add them."),
                Choice("dockSide", "Side", "right", new[]
                {
                    new SettingOption("right", "Right"),
                    new SettingOption("left", "Left"),
                }, dependsOn: "enableShortcutDock"),
                Choice("dockLook", "Look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, "Liquid glass blurs what's behind it. It doesn't show in screenshots or screen shares.", dependsOn: "enableShortcutDock"),
                Toggle("dockBadges", "Unread badges", true,
                    "A red count on an app's tile for its notifications in the notification centre. Needs notifications allowed for Atoll.",
                    dependsOn: "enableShortcutDock")),
        }),

        new SettingsPage("Widgets", "\uE706", C(0xFFD60A), "Weather and world clocks on your desktop, Live Text and hot corners.", new[]
        {
            Group("Weather and clocks",
                Toggle("enableWeatherWidget", "Weather widget", true, "A glass widget on your desktop. Drag it anywhere."),
                new SettingItem("weatherCity", "City", "Your city, e.g. \"Kigali\". Only this name is sent to Open-Meteo, a free weather service.",
                    SettingKind.Text, "", DependsOn: "enableWeatherWidget"),
                Choice("weatherUnits", "Units", "c", new[]
                {
                    new SettingOption("c", "°C"),
                    new SettingOption("f", "°F"),
                }, dependsOn: "enableWeatherWidget"),
                new SettingItem("worldClocks", "World clocks", "Up to 3 cities, separated by commas, e.g. \"London, Tokyo\".",
                    SettingKind.Text, "", DependsOn: "enableWeatherWidget"),
                Choice("widgetLook", "Look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, dependsOn: "enableWeatherWidget")),
            Group("Live Activities",
                Toggle("enableLiveActivities", "Live Activities", true, "Live scores and a flight you're tracking float on top while something is on. Drag them anywhere."),
                new SettingItem("liveTeams", "Teams", "Teams to follow, separated by commas, e.g. \"Lakers, Arsenal\". Scores come from ESPN's public scoreboards.",
                    SettingKind.Text, "", DependsOn: "enableLiveActivities"),
                new SettingItem("liveFlight", "Flight", "A flight's callsign with the 3-letter airline code, e.g. \"UAL123\" for United 123. Only this is sent, to adsb.lol.",
                    SettingKind.Text, "", DependsOn: "enableLiveActivities"),
                Choice("liveLook", "Look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, dependsOn: "enableLiveActivities")),
            Group("Spotlight",
                Toggle("enableSpotlight", "Spotlight", true, "Search apps and files, do maths and convert units from anywhere."),
                Choice("spotlightHotkey", "Shortcut", "alt-space", new[]
                {
                    new SettingOption("alt-space", "Alt+Space"),
                    new SettingOption("ctrl-alt-space", "Ctrl+Alt+Space"),
                }, "Alt+Space replaces the window menu shortcut, and PowerToys Run uses it too.", dependsOn: "enableSpotlight"),
                Choice("spotlightLook", "Look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, dependsOn: "enableSpotlight")),
            Group("Control Center",
                Toggle("enableControlCenter", "Control Center", true, "Press Ctrl+Alt+C for Wi-Fi, Bluetooth, microphone, dark mode, Keep Awake, brightness, sound and now playing."),
                Choice("controlCenterLook", "Look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, dependsOn: "enableControlCenter")),
            Group("Live Text",
                Toggle("enableLiveText", "Live Text", true, "Press Ctrl+Alt+T, then drag over any text on screen, even in pictures or videos, to copy it.")),
            Group("Screen recording",
                Toggle("enableScreenRecording", "Screen recording", true,
                    "Press Ctrl+Alt+R to record the screen under the pointer; a red dot and the time show in the notch. Click the notch or press Ctrl+Alt+R again to stop. Saved to Videos\\Atoll Recordings, without sound.")),
            Group("Hot corners",
                Toggle("enableHotCorners", "Hot corners", true, "Push the pointer into a screen corner and hold it there to run an action."),
                Choice("hotCornerTopLeft", "Top left", "taskview", CornerActions, dependsOn: "enableHotCorners"),
                Choice("hotCornerTopRight", "Top right", "none", CornerActions, dependsOn: "enableHotCorners"),
                Choice("hotCornerBottomLeft", "Bottom left", "none", CornerActions, dependsOn: "enableHotCorners"),
                Choice("hotCornerBottomRight", "Bottom right", "none", CornerActions, dependsOn: "enableHotCorners")),
        }),

        new SettingsPage("Tools", "\uE90F", C(0x30D158), "Everyday Windows helpers: plain-text paste, Look Up, sound outputs, keyboard languages and update restarts.", new[]
        {
            Group("Typing",
                Toggle("enablePastePlain", "Paste and Match Style", true,
                    "Press Ctrl+Alt+V to paste copied text without its fonts, colours or links. Your clipboard is put back afterwards."),
                Toggle("enableLookUp", "Look Up", true,
                    "Select a word in any app and press Ctrl+Alt+D for its definition. Only the word is sent to dictionaryapi.dev, a free dictionary."),
                Toggle("showKeyboardLayoutNotices", "Keyboard language", true,
                    "When Win+Space or Alt+Shift switches the keyboard language, the notch shows the new one. Only when you have more than one.")),
            Group("Apps",
                Toggle("enableAppPill", "App pill", true,
                    "Tap Right Ctrl and type an app's name: it opens, or closes if it's already open."),
                Toggle("enableLaunchpad", "Launchpad", true,
                    "Press Ctrl+Alt+L for all your apps in a full-screen grid. Type to search, Enter opens, scroll for more pages."),
                Choice("launchpadLook", "Launchpad look", "glass", new[]
                {
                    new SettingOption("glass", "Liquid glass"),
                    new SettingOption("black", "Black"),
                }, dependsOn: "enableLaunchpad")),
            Group("Sound",
                Toggle("enableAudioSwitcher", "Sound output switcher", true,
                    "Press Ctrl+Alt+A to pick speakers, headphones or a monitor. Press it again to switch to the next one.")),
            Group("Windows Update",
                Toggle("warnBeforeUpdateRestart", "Warn before update restarts", true,
                    "When an update is waiting for a restart, the notch asks when to restart: tonight at 3:00 AM, now, or later. Reminds you every 4 hours.")),
        }),

        new SettingsPage("Tabs", "", C(0xBF5AF2), "Tabs in the open notch, and their options.", new[]
        {
            Group(null,
                Toggle("showCalendar", "Calendar", true),
                Toggle("enableStatsFeature", "Stats", true),
                Toggle("enableTimerFeature", "Timer", true),
                Toggle("enableLLMUsageFeature", "LLM usage", true),
                Toggle("enableNotes", "Notes", true),
                Toggle("enableClipboardManager", "Clipboard", true)),
            Group("Stats",
                Toggle("showCpuGraph", "CPU", true, dependsOn: "enableStatsFeature"),
                Toggle("showMemoryGraph", "Memory", true, dependsOn: "enableStatsFeature"),
                Toggle("showGpuGraph", "GPU", true, dependsOn: "enableStatsFeature")),
            Group("LLM usage",
                Toggle("enableClaudeProvider", "Claude Code", true, dependsOn: "enableLLMUsageFeature"),
                Toggle("enableCodexProvider", "Codex", true, dependsOn: "enableLLMUsageFeature")),
            Group("Notes",
                Toggle("enableNotePinning", "Pin notes", true, dependsOn: "enableNotes"),
                Toggle("enableNoteSearch", "Search", false, dependsOn: "enableNotes"),
                Toggle("enableNoteColorFiltering", "Filter by colour", false, dependsOn: "enableNotes"),
                Toggle("enableCreateFromClipboard", "New note from clipboard", true, dependsOn: "enableNotes"),
                Toggle("enableNoteCharCount", "Character count", true, dependsOn: "enableNotes")),
            Group("Clipboard",
                Slider("clipboardHistorySize", "History size", 3, 1, 50, 1, "items", dependsOn: "enableClipboardManager", integer: true),
                Toggle("persistClipboardHistory", "Keep history after restart", true, dependsOn: "enableClipboardManager")),
        }),

        new SettingsPage("Gestures", "", C(0x40C8E0), "Scroll and swipe on the notch with a touchpad or mouse wheel.", new[]
        {
            Group(null,
                Toggle("enableGestures", "Gestures", true, "Scroll down on the notch to open it."),
                Toggle("closeGestureEnabled", "Scroll up to close", true, dependsOn: "enableGestures"),
                Toggle("reverseScrollGestures", "Reverse scrolling", false, dependsOn: "enableGestures"),
                Slider("gestureSensitivity", "Scroll distance", 200, 40, 400, 10, "",
                    "Lower opens with a shorter scroll.", dependsOn: "enableGestures")),
            Group("Music",
                Toggle("enableHorizontalMusicGestures", "Swipe sideways on the player", true, dependsOn: "enableGestures"),
                Choice("musicGestureBehavior", "A swipe", "track", new[]
                {
                    new SettingOption("track", "Skips the track"),
                    new SettingOption("tenSecond", "Seeks 10 seconds"),
                }, dependsOn: "enableHorizontalMusicGestures"),
                Toggle("reverseSwipeGestures", "Reverse swipe", false, dependsOn: "enableHorizontalMusicGestures")),
        }),

        new SettingsPage("Fullscreen", "", C(0xFF453A), "Hide the notch over fullscreen apps and games.", new[]
        {
            Group(null,
                Toggle("enableFullscreenMediaDetection", "Hide in fullscreen", true),
                Choice("hideNotchOption", "When", "nowPlayingOnly", new[]
                {
                    new SettingOption("nowPlayingOnly", "Only if it's playing media"),
                    new SettingOption("always", "Always"),
                    new SettingOption("never", "Never"),
                }, dependsOn: "enableFullscreenMediaDetection")),
        }),

        new SettingsPage("Clap", "", C(0xFF375F), "Clap to open apps. Atoll listens to your microphone for claps.", new[]
        {
            Group(null,
                Toggle("enableClapDetection", "Clap detection", false,
                    "Windows shows the microphone-in-use icon while this is on. Nothing is recorded or sent."),
                Slider("clapSensitivity", "Sensitivity", 50, 0, 100, 5, "%",
                    "Raise it if quiet claps are missed, lower it if noise sets it off.", dependsOn: "enableClapDetection", integer: true)),
            Group("Actions",
                new SettingItem("clapOneAction", "One clap", null, SettingKind.App, "browser", DependsOn: "enableClapDetection"),
                new SettingItem("clapTwoAction", "Two claps", null, SettingKind.App, "", DependsOn: "enableClapDetection")),
        }),

        new SettingsPage("Assistant", "", C(0x5E5CE6), "Ask AI from anywhere with Ctrl+Shift+Space.", new[]
        {
            Group(null,
                Toggle("enableAssistant", "Assistant", true, "Type /key in the assistant to change your OpenRouter API key."),
                new SettingItem("assistantModel", "Model", "Any OpenRouter model id.", SettingKind.Text,
                    "nvidia/nemotron-3-ultra-550b-a55b:free", DependsOn: "enableAssistant")),
        }),
    };
}
