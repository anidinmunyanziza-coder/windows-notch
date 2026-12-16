using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Atoll.Core.Models;
using Atoll.Platform.Windows.Interop;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// Keep Awake (caffeinate). The header cup cycles off → 30 min → 1 h → 2 h →
/// until turned off → off. While on, the closed notch shows an amber cup with
/// the time left.
/// </summary>
public partial class NotchWindow
{
    private static readonly int?[] AwakeSteps = { null, 30, 60, 120, 0 }; // null = off, 0 = no limit
    private static readonly Color AwakeAmberColor = Color.FromRgb(0xFF, 0xB3, 0x40);

    private int _awakeStep;
    private DateTime? _awakeUntil;
    private System.Windows.Threading.DispatcherTimer? _awakeTimer;
    private Button? _awakeButton;
    private TextBlock? _awakeBadge;

    private Notice AwakeNotice => new(CupGlyph, AwakeAmberColor, AwakeLeft() ?? "Awake");

    /// <summary>Time left as "1h 12m" / "29m" / "40s"; null when there is no limit.</summary>
    private string? AwakeLeft()
    {
        if (_awakeUntil is not { } until) return null;
        var left = until - DateTime.UtcNow;
        if (left.TotalSeconds < 60) return $"{Math.Max(0, (int)Math.Ceiling(left.TotalSeconds))}s";
        var mins = (int)Math.Ceiling(left.TotalMinutes);
        return mins >= 60 ? $"{mins / 60}h {mins % 60:00}m" : $"{mins}m";
    }

    /// <summary>Keep Awake on (until turned off) or off, e.g. from Control Center.</summary>
    public void SetKeepAwake(bool on)
    {
        if (!on) { StopKeepAwake(); return; }
        _awakeStep = AwakeSteps.Length - 1; // 0 = until turned off
        StartAwakeStep(AwakeSteps[_awakeStep]!.Value);
    }

    private void CycleKeepAwake()
    {
        _awakeStep = (_awakeStep + 1) % AwakeSteps.Length;
        var step = AwakeSteps[_awakeStep];
        if (step is null) { StopKeepAwake(); return; }
        StartAwakeStep(step.Value);
    }

    private void StartAwakeStep(int step)
    {
        KeepAwake.Set(true);
        _awakeUntil = step == 0 ? null : DateTime.UtcNow.AddMinutes(step);
        _logger?.LogInfo($"Keep awake {(step == 0 ? "until turned off" : $"for {step} min")}");
        if (_awakeTimer is null)
        {
            _awakeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _awakeTimer.Tick += (_, _) => OnAwakeTick();
        }
        _awakeTimer.Start();
        RefreshAwakeUi();
    }

    private void StopKeepAwake()
    {
        _awakeStep = 0;
        _awakeUntil = null;
        _awakeTimer?.Stop();
        KeepAwake.Set(false);
        _logger?.LogInfo("Keep awake off");
        RefreshAwakeUi();
    }

    private void OnAwakeTick()
    {
        if (_awakeUntil is { } until && DateTime.UtcNow >= until)
        {
            StopKeepAwake();
            ShowNotice(new Notice(CupGlyph, NoticeGrey, "Sleep allowed"));
            return;
        }
        RefreshAwakeUi();
    }

    private void RefreshAwakeUi()
    {
        if (_awakeButton is not null && _awakeBadge is not null)
        {
            var on = KeepAwake.IsOn;
            if (on) _awakeButton.Foreground = AwakeAmber;
            else _awakeButton.ClearValue(Control.ForegroundProperty);
            _awakeBadge.Text = on ? AwakeLeft() ?? "∞" : "";
            _awakeBadge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _awakeButton.ToolTip = on
                ? (_awakeUntil is null ? "Keeping awake until turned off" : $"Keeping awake: {AwakeLeft()} left") + " · click to change"
                : "Keep awake · click for 30 min, 1 h, 2 h or no limit";
        }
        RefreshLiveText(ClosedPillActivity.Awake, AwakeNotice.Text);
    }

    /// <summary>Updates a live closed activity's text in place, or switches the
    /// pill when that activity starts or ends.</summary>
    private void RefreshLiveText(ClosedPillActivity kind, string text)
    {
        if (_vm.State == NotchState.Open) return;
        if (_closedActivity == kind && DetermineClosedActivity() == kind
            && ContentHost.Child is ClosedNoticeActivity or ClosedFaceActivity)
        {
            if (ContentHost.Child is ClosedNoticeActivity pill) pill.SetText(text);
            else if (ContentHost.Child is ClosedFaceActivity face) face.Caption = AwakeLeft();
            if (Math.Abs(EffectiveClosedWidth - _lastClosedWidth) > 0.5)
            {
                _lastClosedWidth = EffectiveClosedWidth;
                AnimateClosedWidth();
            }
            return;
        }
        RefreshClosedIndicators(forceIfCurrent: null);
    }
}
