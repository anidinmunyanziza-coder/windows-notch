using System;
using System.Linq;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Atoll.Core.Contracts;
using Atoll.Platform.Windows.Interop;
using Atoll.Platform.Windows.Windowing;

namespace Atoll.App;

/// <summary>Everyday Windows tools: Paste and Match Style, Look Up, the sound
/// output switcher and the update restart warning.</summary>
public partial class App
{
    private static KeyTap? _rightCtrl;

    private static void WireTools(IServiceProvider services, ISettingsService settings, ILogger logger, Func<NotchAnchor?> anchor)
    {
        var shortcuts = services.GetRequiredService<IShortcutService>();

        void Hotkey(string name, Key key, string description, string setting, Action run)
        {
            try
            {
                _ = shortcuts.RegisterAsync(new Shortcut
                {
                    Name = name, Key = key, Modifiers = ModifierKeys.Control | ModifierKeys.Alt, Description = description,
                }, () =>
                {
                    if (!settings.Get(setting, true)) return;
                    Current.Dispatcher.BeginInvoke(run);
                });
            }
            catch (Exception ex) { logger.LogWarn($"{description} hotkey unavailable: {ex.Message}"); }
        }

        // Paste and Match Style: Ctrl+Alt+V pastes the clipboard's text without its formatting.
        Hotkey("pastePlain", Key.V, "Paste and Match Style", "enablePastePlain", async () =>
        {
            try { await TextActions.PastePlainAsync(); }
            catch (Exception ex) { logger.LogWarn($"Paste plain: {ex.Message}"); }
        });

        // Launchpad: Ctrl+Alt+L shows every app in a full-screen grid.
        Hotkey("launchpad", Key.L, "Launchpad", "enableLaunchpad",
            () => LaunchpadWindow.Toggle(settings.Get("launchpadLook", "glass") != "black", logger));

        // App pill: a tap of Right Ctrl on its own opens a pill to type an app
        // into; the app opens, or closes if it's already running.
        try
        {
            AssistantWindow? pill = null;
            _rightCtrl = new KeyTap(0xA3); // VK_RCONTROL
            _rightCtrl.Tapped += () =>
            {
                if (!settings.Get("enableAppPill", true)) return;
                Current.Dispatcher.BeginInvoke(() =>
                {
                    pill ??= new AssistantWindow(services.GetRequiredService<IAssistantService>()) { AppsOnly = true };
                    var a = anchor();
                    pill.Toggle(a);
                    logger.LogInfo($"App pill: {(pill.IsShowing ? "open" : "closed")}{(a is null ? " (no notch on this screen)" : "")}");
                });
            };
            Current.Exit += (_, _) => _rightCtrl?.Dispose();
        }
        catch (Exception ex) { logger.LogWarn($"App pill: {ex.Message}"); }

        // Look Up: Ctrl+Alt+D defines the selected word.
        Hotkey("lookUp", Key.D, "Look Up", "enableLookUp", () => LookUpWindow.Start(logger));

        // Sound output: Ctrl+Alt+A shows the outputs; pressed again, switches to the next one.
        void ShowOutputs(bool cycle)
        {
            if (anchor() is not { } a) return;
            var drop = NotchDropWindow.Shared;
            var outputs = AudioSwitcher.Outputs();
            if (outputs.Count == 0) logger.LogWarn($"Sound output: none found ({AudioSwitcher.LastError ?? "no error"})");
            if (cycle && drop.CurrentKey == "audio" && outputs.Count > 1)
            {
                var i = outputs.ToList().FindIndex(o => o.IsDefault);
                Switch(outputs[(i + 1) % outputs.Count]);
                return;
            }
            drop.Present(a, "audio", SystemCards.AudioOutputs(outputs, Switch),
                width: 320, autoClose: TimeSpan.FromSeconds(4), track: anchor);
        }
        void Switch(AudioOutput o)
        {
            if (!o.IsDefault && !AudioSwitcher.SetDefault(o.Id)) logger.LogWarn($"Sound output: couldn't switch to {o.Name}");
            else logger.LogInfo($"Sound output: {o.Name}");
            ShowOutputs(cycle: false);
        }
        Hotkey("audioOutput", Key.A, "Sound output", "enableAudioSwitcher", () => ShowOutputs(cycle: true));

        // Update restart warning.
        var restart = RestartWatcher.Shared;
        void ShowRestart(TimeSpan stay)
        {
            if (!settings.Get("warnBeforeUpdateRestart", true) || anchor() is not { } a) return;
            var drop = NotchDropWindow.Shared;
            void Close() => drop.Dismiss("restart");
            drop.Present(a, "restart", SystemCards.Restart(restart.ScheduledFor,
                tonight: () =>
                {
                    if (restart.ScheduleTonight()) { logger.LogInfo($"Restart scheduled for {restart.ScheduledFor}"); ShowRestart(TimeSpan.FromSeconds(6)); }
                    else logger.LogWarn("Restart: couldn't schedule");
                },
                now: () => { Close(); if (!restart.RestartNow()) logger.LogWarn("Restart: shutdown /r failed"); },
                cancel: () => { restart.Cancel(); Close(); },
                settings: () => { RestartWatcher.OpenSettings(); Close(); },
                dismiss: Close),
                width: 440, autoClose: stay, track: anchor);
        }
        restart.Needed += () => { logger.LogInfo("Restart: an update is waiting"); ShowRestart(TimeSpan.FromSeconds(20)); };
        restart.Start(TimeSpan.FromSeconds(45));
        Current.Exit += (_, _) => restart.Stop();
    }
}
