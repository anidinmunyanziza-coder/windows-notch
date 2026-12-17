using System;
using System.IO;
using System.Windows.Media;
using Atoll.Core.Models;
using Atoll.Platform.Windows.Interop;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Short closed-notch notices (picked colour, finished download, network and
/// Focus changes). A notice raised while the notch is open still shows if the
/// notch closes before it expires.
/// </summary>
public partial class NotchWindow
{
    private static readonly Color NoticeGreen = Color.FromRgb(0x30, 0xD1, 0x58);
    private static readonly Color NoticeBlue = Color.FromRgb(0x0A, 0x84, 0xFF);
    private static readonly Color NoticeRed = Color.FromRgb(0xFF, 0x45, 0x3A);
    private static readonly Color NoticeIndigo = Color.FromRgb(0x8E, 0x8C, 0xFF);
    private static readonly Color NoticeGrey = Color.FromRgb(0xAE, 0xAE, 0xB2);

    private Notice? _notice;
    private DateTime _noticeShownUntil = DateTime.MinValue;
    private System.Windows.Threading.DispatcherTimer? _noticeTimer;

    private bool NoticeActive => _notice is not null && DateTime.UtcNow < _noticeShownUntil;

    /// <summary>Total bytes of downloads in progress; null when none.</summary>
    private long? _downloadBytes;

    private Notice DownloadingNotice => new(ClosedNoticeActivity.DownloadGlyph, NoticeBlue, FormatBytes(_downloadBytes ?? 0));

    /// <summary>A notice with a file or a click action holds the hover-open so it can be clicked.</summary>
    private bool HoldHoverForNotice =>
        _vm.State != NotchState.Open
        && (_closedActivity == ClosedPillActivity.Recording // don't pop open mid-recording; a click stops it
            || (_closedActivity == ClosedPillActivity.Notice && NoticeActive
                && (_notice!.Path is not null || _notice.Click is not null)));

    // ---- Screen recording: red dot and the time so far; click to stop ----

    private static readonly Color RecordRed = Color.FromRgb(0xFF, 0x45, 0x3A);
    private System.Windows.Threading.DispatcherTimer? _recordTick;

    private static Notice RecordingNotice
    {
        get
        {
            var t = DateTime.UtcNow - ScreenRecorder.Shared.StartedAt;
            return new(null, RecordRed, $"{(int)t.TotalMinutes}:{t.Seconds:00}", Swatch: RecordRed);
        }
    }

    private void OnRecordingStarted() => Dispatcher.BeginInvoke(() =>
    {
        _recordTick ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _recordTick.Tick -= OnRecordTick;
        _recordTick.Tick += OnRecordTick;
        _recordTick.Start();
        RefreshClosedIndicators(forceIfCurrent: null);
    });

    private void OnRecordTick(object? sender, EventArgs e) =>
        RefreshLiveText(ClosedPillActivity.Recording, RecordingNotice.Text);

    private void OnRecordingStopped(string? path, string? error) => Dispatcher.BeginInvoke(() =>
    {
        _recordTick?.Stop();
        if (path is not null)
            ShowNotice(new Notice(ClosedNoticeActivity.DownloadGlyph, NoticeBlue, "Recording saved", Path: path), 5);
        else
        {
            _logger?.LogWarn($"Screen recording: {error}");
            ShowNotice(new Notice(null, RecordRed, "Recording failed", Swatch: RecordRed), 4);
        }
        RefreshClosedIndicators(forceIfCurrent: null);
    });

    private static string FormatBytes(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.00} GB"
        : b >= 1L << 20 ? $"{b / (double)(1L << 20):0.0} MB"
        : $"{Math.Max(1, b >> 10)} KB";

    /// <summary>Click on a download notice: show the file in Explorer.</summary>
    private bool TryRevealNoticeFile()
    {
        if (!HoldHoverForNotice) return false;
        if (_closedActivity == ClosedPillActivity.Recording)
        {
            ScreenRecorder.Shared.Stop();
            return true;
        }
        if (_notice!.Click is { } click)
        {
            _noticeShownUntil = DateTime.MinValue;
            UpdateContent();
            click();
            return true;
        }
        if (_notice.Path is not { } path) return false;
        _noticeShownUntil = DateTime.MinValue;
        UpdateContent();
        try
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex) { _logger?.LogWarn($"Reveal {path} failed: {ex.Message}"); }
        return true;
    }

    private void ShowNotice(Notice notice, double seconds = 3)
    {
        _logger?.LogInfo($"Notice: {notice.Text}");
        _notice = notice;
        _noticeShownUntil = DateTime.UtcNow.AddSeconds(seconds);

        if (_noticeTimer is null)
        {
            _noticeTimer = new System.Windows.Threading.DispatcherTimer();
            _noticeTimer.Tick += (_, _) =>
            {
                _noticeTimer.Stop();
                if (_vm.State != NotchState.Open) UpdateContent();
                // The pointer rested on a clickable notice: open as usual now.
                if (_isHovering && _vm.State != NotchState.Open) _hoverTimer.Start();
            };
        }
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(seconds);
        _noticeTimer.Start();

        if (_vm.State != NotchState.Open) UpdateContent();
    }

    private void AttachNoticeSources()
    {
        DownloadWatcher.Shared.Completed += OnDownloadCompleted;
        AttachBuddy();
        AppUpdater.Shared.Available += OnUpdateAvailable;
        AppUpdater.Shared.Status += OnUpdateStatus;
        DownloadWatcher.Shared.Progress += OnDownloadProgress;
        NetworkMonitor.Shared.Changed += OnNetworkChanged;
        FocusMonitor.Shared.Changed += OnFocusChanged;
        ScreenRecorder.Shared.Started += OnRecordingStarted;
        ScreenRecorder.Shared.Stopped += OnRecordingStopped;
        KeyboardLayoutMonitor.Shared.Changed += OnKeyboardLayoutChanged;
        KeyboardLayoutMonitor.Shared.Start();
    }

    private void DetachNoticeSources()
    {
        DownloadWatcher.Shared.Completed -= OnDownloadCompleted;
        DetachBuddy();
        AppUpdater.Shared.Available -= OnUpdateAvailable;
        AppUpdater.Shared.Status -= OnUpdateStatus;
        DownloadWatcher.Shared.Progress -= OnDownloadProgress;
        NetworkMonitor.Shared.Changed -= OnNetworkChanged;
        FocusMonitor.Shared.Changed -= OnFocusChanged;
        ScreenRecorder.Shared.Started -= OnRecordingStarted;
        ScreenRecorder.Shared.Stopped -= OnRecordingStopped;
        KeyboardLayoutMonitor.Shared.Changed -= OnKeyboardLayoutChanged;
        KeyboardLayoutMonitor.Shared.Stop();
    }

    /// <summary>Win+Space or Alt+Shift switched the keyboard layout: flash the new one.</summary>
    private void OnKeyboardLayoutChanged(string code, string name)
    {
        if (!_shell.GetSetting("showKeyboardLayoutNotices", true)) return;
        ShowNotice(new Notice(ClosedNoticeActivity.KeyboardGlyph, NoticeBlue, $"{code} · {name}"), 1.8);
    }

    /// <summary>A new release: click the notice to install it.</summary>
    private void OnUpdateAvailable(UpdateInfo info) =>
        ShowNotice(new Notice(ClosedNoticeActivity.DownloadGlyph, NoticeBlue,
            $"Update {info.Version.ToString(3)} · click to install",
            Click: () => _ = AppUpdater.Shared.InstallAsync()), 15);

    private void OnUpdateStatus(string text) =>
        ShowNotice(new Notice(ClosedNoticeActivity.DownloadGlyph, NoticeBlue, text), 6);

    private void OnDownloadCompleted(string path) =>
        Dispatcher.BeginInvoke(() =>
        {
            QueueBuddy(BuddyReaction.Happy);
            if (!_shell.GetSetting("showDownloadNotices", true)) return;
            ShowNotice(new Notice(ClosedNoticeActivity.DownloadGlyph, NoticeGreen, Path.GetFileName(path), Path: path), 5);
        });

    private void OnDownloadProgress(long? bytes) =>
        Dispatcher.BeginInvoke(() =>
        {
            _downloadBytes = bytes;
            RefreshLiveText(ClosedPillActivity.Downloading, DownloadingNotice.Text);
        });

    private void OnNetworkChanged(NetworkSnapshot old, NetworkSnapshot now) =>
        Dispatcher.BeginInvoke(() =>
        {
            _netOnline = now.Online;
            if (!_shell.GetSetting("showNetworkNotices", true)) return;
            if (old.Online && !now.Online)
                ShowNotice(new Notice(ClosedNoticeActivity.WifiOffGlyph, NoticeRed, "Offline"));
            else if (now.Online && (!old.Online || old.Name != now.Name))
                ShowNotice(new Notice(now.Wlan ? ClosedNoticeActivity.WifiGlyph : ClosedNoticeActivity.EthernetGlyph,
                    NoticeBlue, now.Name ?? "Online"));
            else if (old.Vpn != now.Vpn)
                ShowNotice(new Notice(ClosedNoticeActivity.LockGlyph, now.Vpn ? NoticeGreen : NoticeGrey,
                    now.Vpn ? "VPN on" : "VPN off"));
        });

    private void OnFocusChanged(bool on) =>
        Dispatcher.BeginInvoke(() =>
        {
            _dndOn = on;
            if (!_shell.GetSetting("showFocusNotices", true)) return;
            ShowNotice(new Notice(ClosedNoticeActivity.MoonGlyph, on ? NoticeIndigo : NoticeGrey,
                on ? "Do not disturb" : "Notifications on"));
        });

    private void OnColorPicked(string hex)
    {
        try { System.Windows.Clipboard.SetText(hex); } catch { /* clipboard busy */ }
        var c = (Color)ColorConverter.ConvertFromString(hex);
        ShowNotice(new Notice(null, c, hex + " copied", c));
    }
}
