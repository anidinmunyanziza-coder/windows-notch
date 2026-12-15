using System;
using System.Collections.Generic;

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Atoll.Core.Models;
using Atoll.Platform.Windows.Interop;
using Microsoft.Win32;

namespace Atoll.Platform.Windows.Windowing;

/// <summary>
/// The buddy's brain: picks the face's mood from what the PC is doing (idle,
/// typing, offline, on a call …) and plays one-shot reactions on events.
/// Reactions raised while another activity holds the pill play as an
/// afterglow when the face comes back.
/// </summary>
public partial class NotchWindow
{
    private const double SleepAfterSeconds = 300;
    private static readonly TimeSpan PendingLife = TimeSpan.FromSeconds(20);

    private DispatcherTimer? _buddyTimer;
    private int _buddyTicks;
    private BuddyReaction? _buddyPending;
    private DateTime _buddyPendingUntil;
    private bool _assistantThinking;
    private bool _netOnline = true;
    private bool _dndOn;
    private bool _fullscreenSeen;
    private bool _buddyAsleep;
    private bool _onBatteryLow;
    private DateTime _vibeSince = DateTime.MaxValue;
    private DateTime _lastAudio = DateTime.MinValue;
    private readonly Queue<DateTime> _keyTimes = new();
    private DateTime _morningDate = DateTime.Today;
    private double _lastVolume = -1;
    private TimeSpan _lastTimerRemaining = TimeSpan.MaxValue;
    private bool _timerWasActive;

    // Petting: back-and-forth rubbing over the pill.
    private int _petLastX = int.MinValue;
    private int _petDir;
    private readonly List<DateTime> _petFlips = new();

    private BuddySkin BuddyLook => _shell.GetSetting("buddyLook", "classic") switch
    {
        "cat" => BuddySkin.Cat,
        "robot" => BuddySkin.Robot,
        "bear" => BuddySkin.Bear,
        _ => BuddySkin.Classic,
    };

    private ClosedFaceActivity? CurrentFace =>
        _vm.State != NotchState.Open ? ContentHost.Child as ClosedFaceActivity : null;

    /// <summary>Rubbing the pill holds off hover-to-open.</summary>
    private bool HoldHoverForBuddy =>
        _petFlips.Count > 0 && DateTime.UtcNow - _petFlips[^1] < TimeSpan.FromMilliseconds(450);

    private ClosedFaceActivity CreateFace(string? caption = null)
    {
        var face = new ClosedFaceActivity(BuddyLook, ComputeMood(), caption);
        if (_buddyPending is { } r && DateTime.UtcNow < _buddyPendingUntil) face.Play(r);
        _buddyPending = null;
        return face;
    }

    /// <summary>Plays now if the face is showing; otherwise keeps it for the
    /// face's return when <paramref name="afterglow"/>.</summary>
    private void QueueBuddy(BuddyReaction r, bool afterglow = true)
    {
        if (CurrentFace is { } face && !_dragging)
        {
            face.Play(r);
            return;
        }
        if (!afterglow) return;
        _buddyPending = r;
        _buddyPendingUntil = DateTime.UtcNow + PendingLife;
    }

    private void AttachBuddy()
    {
        _netOnline = NetworkMonitor.Shared.Current.Online;
        _dndOn = FocusMonitor.Shared.IsOn;
        _ = CapsLockMonitor.Shared; // the keyboard sink feeds KeyPressed
        CapsLockMonitor.KeyPressed += OnBuddyKey;
        BuddySignals.Reaction += OnBuddySignal;
        BuddySignals.ThinkingChanged += OnBuddyThinking;
        SystemEvents.SessionSwitch += OnBuddySessionSwitch;
        _buddyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _buddyTimer.Tick += (_, _) => OnBuddyTick();
        _buddyTimer.Start();
    }

    private void DetachBuddy()
    {
        _buddyTimer?.Stop();
        CapsLockMonitor.KeyPressed -= OnBuddyKey;
        BuddySignals.Reaction -= OnBuddySignal;
        BuddySignals.ThinkingChanged -= OnBuddyThinking;
        SystemEvents.SessionSwitch -= OnBuddySessionSwitch;
    }

    private void OnBuddyTick()
    {
        var face = CurrentFace;
        if (face is not null && !_dragging)
        {
            var inside = IsCursorInsideSurface();
            face.Hovered = inside;
            if (inside) TrackPet(face);
            else { _petFlips.Clear(); _petLastX = int.MinValue; }
        }

        if (++_buddyTicks % 6 != 0) return; // the rest ~2× a second
        SampleAudio();
        UpdateIdle();
        if (_buddyTicks % 24 == 0) ReadBattery();
        if (face is not null) face.Mood = ComputeMood();
    }

    private BuddyMood ComputeMood()
    {
        var now = DateTime.UtcNow;
        while (_keyTimes.Count > 0 && now - _keyTimes.Peek() > TimeSpan.FromSeconds(3)) _keyTimes.Dequeue();

        if (_assistantThinking) return BuddyMood.Thinking;
        if (ShowMicIndicator) return BuddyMood.Call;
        if (KeepAwake.IsOn) return BuddyMood.Wired;
        if (_onBatteryLow) return BuddyMood.LowBattery;
        if (!_netOnline) return BuddyMood.Sad;
        if (_buddyAsleep) return BuddyMood.Sleeping;
        if (_dndOn) return BuddyMood.Dozing;
        if (_keyTimes.Count >= 12) return BuddyMood.Focused; // ~4 keys a second
        if (_fullscreenSeen) return BuddyMood.Cool;
        if (_vibeSince != DateTime.MaxValue && now - _vibeSince > TimeSpan.FromSeconds(2)) return BuddyMood.Vibing;
        if (DateTime.Now.Hour < 5) return BuddyMood.NightOwl;
        return BuddyMood.Neutral;
    }

    // ------------------------------------------------------------------
    // Sensors
    // ------------------------------------------------------------------

    private void UpdateIdle()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return;
        var idle = (uint)Environment.TickCount - info.dwTime;
        if (!_buddyAsleep && idle > SleepAfterSeconds * 1000)
        {
            _buddyAsleep = true;
        }
        else if (_buddyAsleep && idle < 1000)
        {
            _buddyAsleep = false;
            if (CurrentFace is { IsReacting: false }) QueueBuddy(BuddyReaction.Wake, afterglow: false);
        }
    }

    /// <summary>Sound without a media session (games, videos in a browser
    /// tab without metadata) gets the buddy vibing.</summary>
    private void SampleAudio()
    {
        var now = DateTime.UtcNow;
        if (AudioMeter.Shared.Peak > 0.03f)
        {
            _lastAudio = now;
            if (_vibeSince == DateTime.MaxValue) _vibeSince = now;
        }
        else if (now - _lastAudio > TimeSpan.FromSeconds(2.5))
        {
            _vibeSince = DateTime.MaxValue;
        }
    }

    private void ReadBattery()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var s)) return;
        _onBatteryLow = s.ACLineStatus == 0 && (s.BatteryFlag & 128) == 0
            && s.BatteryLifePercent != 255 && s.BatteryLifePercent < 15;
    }

    private void TrackPet(ClosedFaceActivity face)
    {
        if (!NativeMethods.GetCursorPos(out var p)) return;
        if (_petLastX == int.MinValue) { _petLastX = p.X; return; }
        var dx = p.X - _petLastX;
        if (Math.Abs(dx) < 4) return;
        _petLastX = p.X;

        var now = DateTime.UtcNow;
        var dir = Math.Sign(dx);
        if (_petDir != 0 && dir != _petDir) _petFlips.Add(now);
        _petDir = dir;
        _petFlips.RemoveAll(t => now - t > TimeSpan.FromSeconds(1.2));
        if (_petFlips.Count >= 3) face.Play(BuddyReaction.Pet);
    }

    private void OnBuddyKey(ushort vkey)
    {
        _keyTimes.Enqueue(DateTime.UtcNow);
        var shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
        var win = (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;
        if (vkey == 0x2C || (vkey == 0x53 && shift && win)) // PrtSc, Win+Shift+S
            QueueBuddy(BuddyReaction.Screenshot, afterglow: false);
    }

    private void OnBuddySignal(BuddyReaction r) =>
        Dispatcher.BeginInvoke(() => QueueBuddy(r, afterglow: r != BuddyReaction.Clap));

    private void OnBuddyThinking(bool on) =>
        Dispatcher.BeginInvoke(() =>
        {
            _assistantThinking = on;
            if (CurrentFace is { } face) face.Mood = ComputeMood();
        });

    /// <summary>The first unlock of the day, in the morning, says hi.</summary>
    private void OnBuddySessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason != SessionSwitchReason.SessionUnlock) return;
        Dispatcher.BeginInvoke(() =>
        {
            var now = DateTime.Now;
            if (_morningDate == now.Date || now.Hour is < 5 or >= 12) return;
            _morningDate = now.Date;
            QueueBuddy(BuddyReaction.Morning);
        });
    }

    // Hooks called from the existing event handlers.

    private void BuddyOnVolume(float level, bool muted)
    {
        if (!muted && level >= 0.995f && _lastVolume is >= 0 and < 0.995) QueueBuddy(BuddyReaction.Loud);
        _lastVolume = muted ? 0 : level;
    }

    private void BuddyOnTimer(Atoll.Core.Contracts.TimerState? t)
    {
        var active = t?.IsActive == true;
        // Stopping the timer also ends it; only a run-out counts.
        if (_timerWasActive && !active && _lastTimerRemaining <= TimeSpan.FromSeconds(1.5))
            QueueBuddy(BuddyReaction.TimerDone);
        _timerWasActive = active;
        _lastTimerRemaining = active ? t!.Remaining : TimeSpan.MaxValue;
    }

    private void BuddyAfterDrag()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        t.Tick += (_, _) => { t.Stop(); QueueBuddy(BuddyReaction.Dizzy, afterglow: false); };
        t.Start();
    }

    /// <summary>"thanks" to the assistant earns heart eyes.</summary>
    public static bool IsThanks(string text) =>
        Regex.IsMatch(text, @"\b(thanks?|thank\s*you|thx|ty|tysm|love\s+(you|u|it))\b", RegexOptions.IgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
