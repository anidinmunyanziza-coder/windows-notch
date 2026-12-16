using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Atoll.Platform.Windows.Interop;

namespace Atoll.Platform.Windows.Windowing;

public enum BuddySkin { Classic, Cat, Robot, Bear }

/// <summary>Ongoing states, chosen by the notch from what the PC is doing.</summary>
public enum BuddyMood { Neutral, Sleeping, Focused, Thinking, Sad, Wired, Dozing, LowBattery, Call, NightOwl, Vibing, Cool }

/// <summary>One-shot reactions; the face returns to its mood afterwards.</summary>
public enum BuddyReaction { Wake, Wink, Yawn, Sneeze, Clap, Happy, Charge, Pet, Dizzy, Loud, Screenshot, Morning, TimerDone, Love }

/// <summary>Lets other parts of the app (claps, the assistant) poke the buddy.
/// Events may arrive on any thread.</summary>
public static class BuddySignals
{
    public static event Action<BuddyReaction>? Reaction;
    public static event Action<bool>? ThinkingChanged;
    public static void React(BuddyReaction r) => Reaction?.Invoke(r);
    public static void SetThinking(bool on) => ThinkingChanged?.Invoke(on);
}

/// <summary>
/// The idle buddy on the empty closed pill — grown from the original's
/// "not human face" (two 4pt eyes over a 10×2 mouth in a 20pt wing). Drawn on a
/// 50-unit design grid scaled to the 20pt wing, with four looks (classic, cat,
/// robot, bear), ongoing moods (asleep, focused, on a call …) and one-shot
/// reactions (happy, dizzy, sneeze …). Effects float out to the left of the
/// face into the empty pill. Shown when nothing is playing and
/// Defaults[.showNotHumanFace] is on.
/// </summary>
public sealed class ClosedFaceActivity : UserControl
{
    /// <summary>Wing = effectiveClosedNotchHeight − 12; HStack spacing 8 each side.</summary>
    private const double Wing = 20;
    private const double Spacing = 8;
    /// <summary>Design units (50 per face) to DIPs.</summary>
    private const double K = Wing / 50.0;

    private const double EyeY = 17, EyeLX = 15, EyeRX = 35, MouthY = 37;

    public static double PillWidth(double closedWidth, string? caption = null) =>
        closedWidth + 2 * (Wing + Spacing) - 20 + CaptionWidth(caption);

    public BuddySkin Skin { get; }

    // ── palette ───────────────────────────────────────────────────────────
    private static readonly Brush White = Brushes.White;
    private static readonly Brush Pink = Frozen(0xFF, 0x37, 0x5F);
    private static readonly Brush Blush = Frozen(0xFF, 0x6B, 0x8B, 0xCC);
    private static readonly Brush CatPink = Frozen(0xFF, 0x8F, 0xA3);
    private static readonly Brush Amber = Frozen(0xFF, 0xB3, 0x40);
    private static readonly Brush Green = Frozen(0x30, 0xD1, 0x58);
    private static readonly Brush Red = Frozen(0xFF, 0x45, 0x3A);
    private static readonly Brush Orange = Frozen(0xFF, 0x95, 0x03);
    private static readonly Brush Yellow = Frozen(0xFF, 0xD6, 0x0A);
    private static readonly Brush Indigo = Frozen(0x5E, 0x5C, 0xE6);
    private static readonly Brush Grey = Frozen(0x8E, 0x8E, 0x93);
    private static readonly Brush Steam = Frozen(0xBB, 0xBB, 0xBB);
    private static readonly Brush Tear = Frozen(0x64, 0xB5, 0xF6);
    private static readonly Brush Lens = Frozen(0x1C, 0x1C, 0x1E);
    private static readonly Brush[] Confetti = { Pink, Yellow, Green, Frozen(0x0A, 0x84, 0xFF), Frozen(0xBF, 0x5A, 0xF2) };

    // ── shapes (centred on 0,0) ───────────────────────────────────────────
    private enum Eye { Dot, Happy, Closed, Squint, Thin, HalfLid, Spiral, Heart, ChevronR, ChevronL, Hidden }
    private enum Mouth { Line, Smile, SmallSmile, Frown, Oh, Small, Tiny, Flat, Wide, Yawn, Grin, Smirk, Gritted, Wavy }

    private static readonly Geometry GHappy = G("M -4.6,2.2 Q 0,-5 4.6,2.2");
    private static readonly Geometry GClosed = G("M -4.6,-1.6 Q 0,5 4.6,-1.6");
    private static readonly Geometry GSpiral = G("M 0,0 A 1,1 0 0 1 2,0 A 2,2 0 0 1 -2,0 A 3,3 0 0 1 4,0 A 4,4 0 0 1 -4,0");
    private static readonly Geometry GHeart = G("M 0,5 C -4,2 -6,0 -6,-2.3 C -6,-4.1 -4.6,-5.5 -2.8,-5.5 C -1.6,-5.5 -0.6,-4.8 0,-3.9 C 0.6,-4.8 1.6,-5.5 2.8,-5.5 C 4.6,-5.5 6,-4.1 6,-2.3 C 6,0 4,2 0,5 Z");
    private static readonly Geometry GChevR = G("M -3,-4 L 3,0 L -3,4");
    private static readonly Geometry GChevL = G("M 3,-4 L -3,0 L 3,4");
    private static readonly Geometry GSmile = G("M -8.5,-3.5 Q 0,6.5 8.5,-3.5");
    private static readonly Geometry GSmallSmile = G("M -5.5,-2.5 Q 0,4.5 5.5,-2.5");
    private static readonly Geometry GFrown = G("M -7.5,3 Q 0,-5 7.5,3");
    private static readonly Geometry GGrin = G("M -11,-4 H 11 C 11,3 6,7 0,7 C -6,7 -11,3 -11,-4 Z");
    private static readonly Geometry GWavy = G("M -7,0 Q -3.5,-3 0,0 T 7,0");
    private static readonly Geometry GStar = G("M 6,0 L 7.2,4.8 L 12,6 L 7.2,7.2 L 6,12 L 4.8,7.2 L 0,6 L 4.8,4.8 Z");
    private static readonly Geometry GHeartP = G("M 6,10.5 C 2,7.5 0,5.5 0,3.2 C 0,1.4 1.4,0 3.2,0 C 4.4,0 5.4,0.7 6,1.6 C 6.6,0.7 7.6,0 8.8,0 C 10.6,0 12,1.4 12,3.2 C 12,5.5 10,7.5 6,10.5 Z");
    private static readonly Geometry GDrop = G("M 2.5,0 C 4,3 5,4.5 5,5.5 C 5,7 3.9,8 2.5,8 C 1.1,8 0,7 0,5.5 C 0,4.5 1,3 2.5,0 Z");
    private static readonly Geometry GNote1 = G("M 4.5,11 V 0 C 5.5,2 8,2.5 8,5");
    private static readonly Geometry GNote2 = G("M 4,11 V 1 L 10.5,0 V 9");
    private static readonly Geometry GWisp = G("M 4,15 C 1,12 7,9 4,6 C 1,3 6,1 4,0");
    private static readonly Geometry GWave = G("M 8,2 C 2,7 2,15 8,20");

    // ── visual tree ───────────────────────────────────────────────────────
    private readonly Canvas _fx = new() { IsHitTestVisible = false };
    private readonly Canvas _head = new() { Width = 50, Height = 50 };
    private readonly Canvas _acc = new();
    private readonly Path _eyeL = new(), _eyeR = new(), _mouth = new();
    private readonly ScaleTransform _sclL = new(), _sclR = new();
    private readonly RotateTransform _rotL = new(), _rotR = new();
    private readonly ScaleTransform _blink = new(1, 1, 25, EyeY);
    private readonly TranslateTransform _look = new();
    private readonly TranslateTransform _headMove = new();
    private readonly RotateTransform _headRot = new(0, 25, 30);
    private readonly ScaleTransform _headScale = new(1, 1, 25, 30);
    private readonly TextBlock _caption;
    private readonly Rectangle _flash;

    // ── state ─────────────────────────────────────────────────────────────
    private BuddyMood _mood;
    private bool _reacting;
    private BuddyReaction _reaction;
    private bool _hovered;
    private bool _tracking;
    private bool _blinkAllowed = true;
    private Mouth _mouthShape;
    private Vector _lookTarget;
    private DateTime _nextGlance;
    private readonly List<DispatcherTimer> _moodTimers = new();
    private readonly List<DispatcherTimer> _reactTimers = new();
    private DispatcherTimer? _reactEnd;
    private readonly DispatcherTimer _blinkTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _lookTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly DispatcherTimer _quirkTimer = new();
    private static readonly Random Rng = new();

    public ClosedFaceActivity(BuddySkin skin = BuddySkin.Classic, BuddyMood mood = BuddyMood.Neutral, string? caption = null)
    {
        Skin = skin;
        _mood = mood;
        IsHitTestVisible = false;

        // Eyes: per-eye scale + rotate around their centres; the pair shares
        // the blink squash and the look offset.
        foreach (var (eye, x, s, r) in new[] { (_eyeL, EyeLX, _sclL, _rotL), (_eyeR, EyeRX, _sclR, _rotR) })
        {
            Canvas.SetLeft(eye, x);
            Canvas.SetTop(eye, EyeY);
            eye.RenderTransform = new TransformGroup { Children = { s, r } };
            eye.StrokeStartLineCap = eye.StrokeEndLineCap = PenLineCap.Round;
            eye.StrokeLineJoin = PenLineJoin.Round;
        }
        var eyes = new Canvas
        {
            Width = 50, Height = 50,
            RenderTransform = new TransformGroup { Children = { _blink, _look } },
            Children = { _eyeL, _eyeR },
        };
        Canvas.SetLeft(_mouth, 25);
        Canvas.SetTop(_mouth, MouthY);
        _mouth.StrokeStartLineCap = _mouth.StrokeEndLineCap = PenLineCap.Round;

        _head.RenderTransform = new TransformGroup { Children = { _headScale, _headRot, _headMove } };
        _head.Children.Add(BuildSkin(skin));
        _head.Children.Add(eyes);
        _head.Children.Add(_mouth);
        _head.Children.Add(_acc);

        var stage = new Canvas
        {
            Width = 50, Height = 50,
            RenderTransform = new ScaleTransform(K, K),
            Children = { _fx, _head },
        };
        var host = new Canvas { Width = Wing, Height = Wing, VerticalAlignment = VerticalAlignment.Center, Children = { stage } };

        _caption = new TextBlock
        {
            FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Amber,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            Text = caption ?? "",
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(_caption, FontNumeralAlignment.Tabular);

        _flash = new Rectangle { Fill = White, Opacity = 0, IsHitTestVisible = false, Margin = new Thickness(-40, -12, -12, -12) };

        var root = new Grid { Margin = new Thickness(0, 0, Spacing - 2, 0) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Wing) });
        Grid.SetColumn(host, 2);
        Grid.SetColumnSpan(_flash, 3);
        root.Children.Add(_caption);
        root.Children.Add(host);
        root.Children.Add(_flash);
        Content = root;

        _blinkTimer.Tick += (_, _) => Blink();
        _lookTimer.Tick += (_, _) => UpdateLook();
        _quirkTimer.Tick += (_, _) => Quirk();
        Loaded += (_, _) =>
        {
            ApplyMood();
            _blinkTimer.Start();
            _lookTimer.Start();
            ScheduleQuirk();
        };
        Unloaded += (_, _) =>
        {
            _blinkTimer.Stop();
            _lookTimer.Stop();
            _quirkTimer.Stop();
            StopAll(_moodTimers);
            StopAll(_reactTimers);
            _reactEnd?.Stop();
        };
    }

    // ==================================================================
    // Public surface
    // ==================================================================

    public BuddyMood Mood
    {
        get => _mood;
        set
        {
            if (value == _mood) return;
            _mood = value;
            if (!_reacting && IsLoaded) ApplyMood();
        }
    }

    /// <summary>Short text beside the face (Keep Awake time left).</summary>
    public string? Caption
    {
        get => _caption.Text;
        set => _caption.Text = value ?? "";
    }

    /// <summary>The pointer is over the pill: the neutral face smiles.</summary>
    public bool Hovered
    {
        set
        {
            if (_hovered == value) return;
            _hovered = value;
            if (!_reacting && _mood == BuddyMood.Neutral) SetMouth(value ? Mouth.Smile : Mouth.Line);
        }
    }

    public bool IsReacting => _reacting;

    public void Play(BuddyReaction r)
    {
        if (!IsLoaded) { Loaded += (_, _) => Play(r); return; }

        // Petting keeps going while the rubbing does.
        if (_reacting && _reaction == r && r == BuddyReaction.Pet)
        {
            EndIn(2000);
            return;
        }

        StopAll(_reactTimers);
        _reacting = true;
        _reaction = r;
        ResetVisuals();

        switch (r)
        {
            case BuddyReaction.Wake:
                SetEyes(Eye.Closed); SetMouth(Mouth.Small);
                After(450, () => { SetEyes(Eye.Dot); EyeScale(1.45); SetMouth(Mouth.Oh); Hop(8, 350); });
                EndIn(1600);
                break;
            case BuddyReaction.Wink:
                SetEye(_eyeL, Eye.Dot); SetEye(_eyeR, Eye.Closed); SetMouth(Mouth.Smile);
                EndIn(800);
                break;
            case BuddyReaction.Yawn:
                SetEyes(Eye.Squint); SetMouth(Mouth.Yawn);
                Animate(_headRot, RotateTransform.AngleProperty, 0, -5, 700, autoReverse: true);
                EndIn(1500);
                break;
            case BuddyReaction.Sneeze:
                SetEyes(Eye.Thin); SetMouth(Mouth.Oh);
                Animate(_headRot, RotateTransform.AngleProperty, 0, 8, 700);
                Animate(_headMove, TranslateTransform.XProperty, 0, 3, 700);
                After(900, () =>
                {
                    SetEye(_eyeL, Eye.ChevronR); SetEye(_eyeR, Eye.ChevronL); SetMouth(Mouth.Small);
                    Keys(_headRot, RotateTransform.AngleProperty, 450, (0, 8), (0.3, -10), (1, 0));
                    Keys(_headMove, TranslateTransform.XProperty, 450, (0, 3), (0.3, -7), (1, 0));
                    for (var i = 0; i < 9; i++)
                        Spawn(Dot(3, Tear), -2, 32, -20 - Rng.NextDouble() * 30, (Rng.NextDouble() - 0.5) * 24, 600, fadeIn: 0);
                    Spawn(Text("choo!", 16, White), -62, -4, 0, -4, 1100);
                });
                EndIn(2200);
                break;
            case BuddyReaction.Clap:
                SetEyes(Eye.Dot); EyeScale(1.5); SetMouth(Mouth.Oh);
                Keys(_headMove, TranslateTransform.YProperty, 600, (0, 0), (0.25, -12), (0.5, 0), (0.75, -4), (1, 0));
                EndIn(1500);
                break;
            case BuddyReaction.Happy:
                SetEyes(Eye.Happy); SetMouth(Mouth.Smile);
                Every(250, Sparkle);
                Hop(5, 500, 3);
                EndIn(2500);
                break;
            case BuddyReaction.Charge:
                SetEyes(Eye.Happy); SetMouth(Mouth.Smile);
                var bolt = AddAcc(Shape(G("M 11,0 L 1,16 H 8 L 6,28 L 17,11 H 10 Z"), Green), -16, 11);
                bolt.RenderTransformOrigin = new Point(0.5, 0.5);
                var bs = new ScaleTransform(0, 0);
                bolt.RenderTransform = bs;
                Keys(bs, ScaleTransform.ScaleXProperty, 450, (0, 0), (0.6, 1.25), (1, 1));
                Keys(bs, ScaleTransform.ScaleYProperty, 450, (0, 0), (0.6, 1.25), (1, 1));
                After(500, () => bolt.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.6, Ms(450)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) }));
                var spots = new[] { (-24.0, 7.0), (2.0, 5.0), (-20.0, 41.0), (4.0, 39.0) };
                for (var i = 0; i < spots.Length; i++)
                {
                    var (sx, sy) = spots[i];
                    var star = Shape(GStar, i % 2 == 0 ? Green : White);
                    After(250 + i * 110, () => Spawn(star, sx, sy, 0, 0, 800, s0: 0, s1: 1, fadeIn: 0.4));
                }
                Hop(6, 420);
                EndIn(2400);
                break;
            case BuddyReaction.Pet:
                SetEyes(Eye.Happy); SetMouth(Mouth.Smile);
                AddAcc(new Ellipse { Width = 9, Height = 5, Fill = Blush }, -1, 25);
                AddAcc(new Ellipse { Width = 9, Height = 5, Fill = Blush }, 42, 25);
                Animate(_headRot, RotateTransform.AngleProperty, -5, 5, 450, autoReverse: true, forever: true);
                Every(650, () => Spawn(Shape(GHeartP, Pink), 5 + Rng.NextDouble() * 30, -2, 0, -22, 1200, s0: 0.5, s1: 1));
                EndIn(2000);
                break;
            case BuddyReaction.Dizzy:
                SetEyes(Eye.Spiral); SetMouth(Mouth.Wavy);
                Animate(_rotL, RotateTransform.AngleProperty, 0, 360, 900, forever: true);
                Animate(_rotR, RotateTransform.AngleProperty, 0, 360, 900, forever: true);
                Animate(_headRot, RotateTransform.AngleProperty, -7, 7, 700, autoReverse: true, forever: true);
                Orbit();
                EndIn(2600);
                break;
            case BuddyReaction.Loud:
                SetEye(_eyeL, Eye.ChevronR); SetEye(_eyeR, Eye.ChevronL); SetMouth(Mouth.Gritted);
                Animate(_headMove, TranslateTransform.XProperty, -1, 1, 70, autoReverse: true, forever: true);
                Every(450, () => Spawn(Shape(GWave, null, White, 2), -40, 10, 32, 0, 700, s0: 0.6, s1: 1.1));
                EndIn(1800);
                break;
            case BuddyReaction.Screenshot:
                _flash.BeginAnimation(OpacityProperty, Frames(420, (0, 0), (0.25, 0.95), (1, 0)));
                After(120, () => SetEyes(Eye.Closed));
                After(450, () =>
                {
                    SetEyes(Eye.Happy); SetMouth(Mouth.Grin);
                    Keys(_headScale, ScaleTransform.ScaleXProperty, 300, (0, 1), (0.5, 1.12), (1, 1));
                    Keys(_headScale, ScaleTransform.ScaleYProperty, 300, (0, 1), (0.5, 1.12), (1, 1));
                });
                EndIn(1500);
                break;
            case BuddyReaction.Morning:
            {
                var sun = new Canvas { Width = 40, Height = 40 };
                sun.Children.Add(Shape(G("M 20,2 V 6 M 20,34 V 38 M 2,20 H 6 M 34,20 H 38 M 7.3,7.3 L 10,10 M 30,30 L 32.7,32.7 M 7.3,32.7 L 10,30 M 30,10 L 32.7,7.3"), null, Yellow, 2.2));
                sun.Children.Add(Shape(new EllipseGeometry(new Point(20, 20), 9, 9), Frozen(0xFF, 0x9F, 0x0A)));
                AddAcc(sun, -58, 4);
                var rise = new TranslateTransform(0, 46);
                sun.RenderTransform = rise;
                Animate(rise, TranslateTransform.YProperty, 46, 0, 900);
                After(700, () =>
                {
                    SetEyes(Eye.Happy); SetMouth(Mouth.Smile);
                    Spawn(Text("hi!", 20, White), -16, -18, 0, 0, 1900, s0: 0, s1: 1, fadeIn: 0.1);
                });
                EndIn(2800);
                break;
            }
            case BuddyReaction.TimerDone:
                SetEyes(Eye.Dot); EyeScale(1.4); SetMouth(Mouth.Oh);
                Spawn(Text("!", 26, Yellow), 20, -26, 0, 0, 1500, s0: 0, s1: 1, fadeIn: 0.15);
                Hop(7, 350);
                for (var i = 0; i < 16; i++)
                {
                    var a = Math.PI * (1 + Rng.NextDouble());
                    var d = 30 + Rng.NextDouble() * 40;
                    SpawnArc(new Rectangle { Width = 4, Height = 7, RadiusX = 1, RadiusY = 1, Fill = Confetti[i % Confetti.Length] },
                        25, 25, Math.Cos(a) * d * 1.2, Math.Sin(a) * d * 0.6, 30, 1300);
                }
                EndIn(2000);
                break;
            case BuddyReaction.Love:
                SetEyes(Eye.Heart); SetMouth(Mouth.Smile);
                foreach (var s in new[] { _sclL, _sclR })
                {
                    Animate(s, ScaleTransform.ScaleXProperty, 1, 1.25, 350, autoReverse: true, forever: true);
                    Animate(s, ScaleTransform.ScaleYProperty, 1, 1.25, 350, autoReverse: true, forever: true);
                }
                Every(900, () => Spawn(Shape(GHeartP, Blush), 5 + Rng.NextDouble() * 40, -2, 0, -18, 1300, s0: 0.7, s1: 0.7));
                EndIn(2600);
                break;
        }
    }

    // ==================================================================
    // Moods
    // ==================================================================

    private void ApplyMood()
    {
        StopAll(_moodTimers);
        ResetVisuals();
        switch (_mood)
        {
            case BuddyMood.Neutral:
                SetEyes(Eye.Dot); SetMouth(_hovered ? Mouth.Smile : Mouth.Line);
                _tracking = true; _blinkAllowed = true;
                break;
            case BuddyMood.Sleeping:
                SetEyes(Eye.Closed); SetMouth(Mouth.Small);
                Animate(_headMove, TranslateTransform.YProperty, 0, 2, 1300, autoReverse: true, forever: true);
                MoodEvery(900, Zee);
                break;
            case BuddyMood.Focused:
                SetEyes(Eye.Squint); SetMouth(Mouth.Small); _blinkAllowed = true;
                MoodEvery(1400, () => Spawn(Shape(GDrop, Tear), 44, -6, 0, 14, 1100));
                break;
            case BuddyMood.Thinking:
            {
                SetEyes(Eye.Dot); SetMouth(Mouth.Tiny); _lookTarget = new Vector(-3, -3); _blinkAllowed = true;
                var bubble = new Canvas { Width = 46, Height = 30 };
                bubble.Children.Add(Shape(new RectangleGeometry(new Rect(1.5, 1.5, 40, 20), 10, 10), null, White, 2));
                bubble.Children.Add(Shape(new EllipseGeometry(new Point(39, 25.5), 2.2, 2.2), White));
                bubble.Children.Add(Shape(new EllipseGeometry(new Point(44, 28.5), 1.4, 1.4), White));
                for (var i = 0; i < 3; i++)
                {
                    var dot = Shape(new EllipseGeometry(new Point(12 + i * 9.5, 11.5), 2.6, 2.6), White);
                    dot.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(0.25, 1, Ms(525))
                    {
                        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = Ms(i * 175),
                    }));
                    bubble.Children.Add(dot);
                }
                AddAcc(bubble, -40, -9);
                Animate(_headMove, TranslateTransform.YProperty, 0, -1.5, 900, autoReverse: true, forever: true);
                break;
            }
            case BuddyMood.Sad:
                SetEyes(Eye.Dot); _rotL.Angle = -20; _rotR.Angle = 20; _sclL.ScaleY = _sclR.ScaleY = 0.7;
                SetMouth(Mouth.Frown);
                MoodEvery(1800, () => Spawn(Shape(GDrop, Tear), 10, 22, 0, 22, 1500, fadeIn: 0.15));
                break;
            case BuddyMood.Wired:
            {
                SetEyes(Eye.Dot); EyeScale(1.3); SetMouth(Mouth.Wide);
                var cup = new Canvas { Width = 26, Height = 24 };
                cup.Children.Add(Shape(G("M 3,8 H 17 V 15 C 17,19 14,22 10,22 C 6,22 3,19 3,15 Z"), Amber));
                cup.Children.Add(Shape(G("M 17,10 H 19.5 C 21.5,10 22.8,11.4 22.8,13 C 22.8,14.6 21.5,16 19.5,16 H 17"), null, Amber, 2.2));
                AddAcc(cup, -30, 21);
                var flip = false;
                MoodEvery(750, () =>
                {
                    flip = !flip;
                    Spawn(Shape(GWisp, null, Steam, 1.6), flip ? -26 : -20, 8, 0, -18, 1500, s0: 0.6, s1: 1.1, fadeIn: 0.35);
                });
                MoodEvery(1700, () => Keys(_headMove, TranslateTransform.XProperty, 320, (0, 0), (0.2, -1.5), (0.4, 1.5), (0.6, -1), (0.8, 1), (1, 0)));
                break;
            }
            case BuddyMood.Dozing:
                SetEyes(Eye.Closed); SetMouth(Mouth.Tiny);
                MoodEvery(1800, Zee);
                break;
            case BuddyMood.LowBattery:
            {
                SetEyes(Eye.HalfLid); SetMouth(Mouth.Flat);
                var bat = new Canvas { Width = 24, Height = 12 };
                bat.Children.Add(Shape(new RectangleGeometry(new Rect(1, 1, 19, 10), 2.5, 2.5), null, Frozen(0xFF, 0xFF, 0xFF, 0x99), 1.4));
                bat.Children.Add(Shape(new RectangleGeometry(new Rect(21, 4, 2, 4), 1, 1), Frozen(0xFF, 0xFF, 0xFF, 0x99)));
                var cell = Shape(new RectangleGeometry(new Rect(3, 3, 3.5, 6), 1, 1), Red);
                cell.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(1, 0.2, Ms(550)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }));
                bat.Children.Add(cell);
                AddAcc(bat, -36, 18);
                Animate(_headMove, TranslateTransform.YProperty, 0, 4, 2500, hold: true);
                break;
            }
            case BuddyMood.Call:
            {
                SetEyes(Eye.Dot); _blinkAllowed = true;
                var set = new Canvas { Width = 64, Height = 46 };
                set.Children.Add(Shape(G("M 10,24 C 10,4 54,4 54,24"), null, Grey, 3));
                set.Children.Add(Shape(new RectangleGeometry(new Rect(5, 19, 8, 13), 3, 3), Grey));
                set.Children.Add(Shape(new RectangleGeometry(new Rect(51, 19, 8, 13), 3, 3), Grey));
                set.Children.Add(Shape(G("M 55,32 C 55,40 48,42 40,41"), null, Grey, 2));
                // The mic tip glows orange — the microphone-in-use indicator.
                var tip = Shape(new EllipseGeometry(new Point(39, 41), 3, 3), Orange);
                tip.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(1, 0.45, Ms(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }));
                set.Children.Add(tip);
                AddAcc(set, -7, -6);
                MoodEvery(260, () =>
                {
                    var h = new[] { 4.0, 8, 5, 10, 4 }[Rng.Next(5)];
                    var w = h > 6 ? 12 : 18;
                    _mouth.Data = new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h), h / 2, h / 2);
                    _mouth.Fill = White; _mouth.Stroke = null;
                });
                break;
            }
            case BuddyMood.NightOwl:
            {
                SetEyes(Eye.Thin); SetMouth(Mouth.Tiny);
                var cap = new Canvas { Width = 46, Height = 30 };
                cap.Children.Add(Shape(G("M 4,22 C 10,8 26,0 41,6 C 33,8 29,14 31,22 Z"), Indigo));
                cap.Children.Add(Shape(new RectangleGeometry(new Rect(2, 19, 32, 6), 3, 3), White));
                cap.Children.Add(Shape(new EllipseGeometry(new Point(42, 7), 4, 4), White));
                AddAcc(cap, 4, -15);
                Animate(_headRot, RotateTransform.AngleProperty, 0, -4, 1500, autoReverse: true, forever: true);
                MoodEvery(1600, Zee);
                break;
            }
            case BuddyMood.Vibing:
            {
                SetEyes(Eye.Happy); SetMouth(Mouth.SmallSmile);
                Animate(_headRot, RotateTransform.AngleProperty, -6, 6, 500, autoReverse: true, forever: true);
                Animate(_headMove, TranslateTransform.YProperty, 0, -4, 250, autoReverse: true, forever: true);
                var n = 0;
                MoodEvery(550, () =>
                {
                    var note = Shape(n++ % 2 == 0 ? GNote1 : GNote2, null, White, 1.6);
                    var canvas = new Canvas { Width = 11, Height = 14, Children = { note } };
                    canvas.Children.Add(Shape(new EllipseGeometry(new Point(2.6, 11.4), 2.6, 2), White));
                    Spawn(canvas, -8, 20, -20 - Rng.NextDouble() * 20, -30, 1500, rot: 25);
                });
                break;
            }
            case BuddyMood.Cool:
            {
                SetEyes(Eye.Hidden); SetMouth(Mouth.Smirk);
                var shades = new Canvas { Width = 42, Height = 15 };
                shades.Children.Add(Shape(G("M 2,2 H 18 V 8 C 18,11 16,13 12,13 H 8 C 4,13 2,11 2,8 Z"), Lens, White, 1.4));
                shades.Children.Add(Shape(G("M 24,2 H 40 V 8 C 40,11 38,13 34,13 H 30 C 26,13 24,11 24,8 Z"), Lens, White, 1.4));
                shades.Children.Add(Shape(G("M 18,4 H 24"), null, White, 1.4));
                shades.Children.Add(Shape(G("M 5,5 H 10 M 27,5 H 32"), null, Frozen(0xFF, 0xFF, 0xFF, 0x8C), 1.2));
                AddAcc(shades, 4, 10);
                var drop = new TranslateTransform();
                shades.RenderTransform = drop;
                Keys(drop, TranslateTransform.YProperty, 600, (0, -34), (0.7, 3), (1, 0));
                Animate(_headMove, TranslateTransform.YProperty, 0, -2, 800, autoReverse: true, forever: true);
                break;
            }
        }
    }

    // ==================================================================
    // Idle life: blink, look, quirks
    // ==================================================================

    private void Blink()
    {
        _blinkTimer.Interval = TimeSpan.FromMilliseconds(2600 + Rng.Next(1400));
        if (!_blinkAllowed || _reacting) return;
        _blink.BeginAnimation(ScaleTransform.ScaleYProperty, Frames(320, (0, 1), (0.35, 0.15), (0.6, 0.15), (1, 1)));
    }

    /// <summary>Neutral eyes follow the pointer when it is near the notch,
    /// otherwise glance around now and then.</summary>
    private void UpdateLook()
    {
        if (!_reacting && _tracking)
        {
            Vector? target = null;
            if (NativeMethods.GetCursorPos(out var p) && PresentationSource.FromVisual(_head) is not null)
            {
                var c = _head.PointToScreen(new Point(25, 25));
                var d = new Vector(p.X - c.X, p.Y - c.Y);
                if (d.Length < 420 && d.Length > 1) target = new Vector(d.X / d.Length * 4, d.Y / d.Length * 3);
            }
            if (target is { } t) _lookTarget = t;
            else if (DateTime.UtcNow >= _nextGlance)
            {
                _nextGlance = DateTime.UtcNow.AddMilliseconds(1800 + Rng.Next(1600));
                _lookTarget = new Vector(new[] { -3, 0, 3, 0 }[Rng.Next(4)], 0);
            }
        }
        // Ease toward the target, then stop touching it: every change redraws the notch.
        var dx = _lookTarget.X - _look.X;
        var dy = _lookTarget.Y - _look.Y;
        if (Math.Abs(dx) < 0.05 && Math.Abs(dy) < 0.05)
        {
            if (dx != 0) _look.X = _lookTarget.X;
            if (dy != 0) _look.Y = _lookTarget.Y;
            return;
        }
        _look.X += dx * 0.35;
        _look.Y += dy * 0.35;
    }

    private void ScheduleQuirk()
    {
        _quirkTimer.Stop();
        _quirkTimer.Interval = TimeSpan.FromSeconds(90 + Rng.Next(150));
        _quirkTimer.Start();
    }

    private void Quirk()
    {
        ScheduleQuirk();
        if (_reacting || _mood is not (BuddyMood.Neutral or BuddyMood.NightOwl)) return;
        var roll = Rng.NextDouble();
        var night = _mood == BuddyMood.NightOwl;
        Play(night ? (roll < 0.75 ? BuddyReaction.Yawn : BuddyReaction.Wink)
            : roll < 0.45 ? BuddyReaction.Wink : roll < 0.88 ? BuddyReaction.Yawn : BuddyReaction.Sneeze);
    }

    // ==================================================================
    // Building blocks
    // ==================================================================

    private void ResetVisuals()
    {
        _acc.Children.Clear();
        _tracking = false;
        _blinkAllowed = false;
        _lookTarget = default;
        foreach (var (t, props) in new (Animatable, DependencyProperty[])[]
        {
            (_headMove, new[] { TranslateTransform.XProperty, TranslateTransform.YProperty }),
            (_headRot, new[] { RotateTransform.AngleProperty }),
            (_headScale, new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }),
            (_sclL, new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }),
            (_sclR, new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }),
            (_rotL, new[] { RotateTransform.AngleProperty }),
            (_rotR, new[] { RotateTransform.AngleProperty }),
        })
        {
            foreach (var p in props) t.BeginAnimation(p, null);
        }
        _headMove.X = _headMove.Y = 0;
        _headRot.Angle = 0;
        _headScale.ScaleX = _headScale.ScaleY = 1;
        _sclL.ScaleX = _sclL.ScaleY = _sclR.ScaleX = _sclR.ScaleY = 1;
        _rotL.Angle = _rotR.Angle = 0;
    }

    private void EyeScale(double s) => _sclL.ScaleX = _sclL.ScaleY = _sclR.ScaleX = _sclR.ScaleY = s;

    private void SetEyes(Eye e) { SetEye(_eyeL, e); SetEye(_eyeR, e); }

    private void SetEye(Path p, Eye e)
    {
        p.Fill = null; p.Stroke = null; p.StrokeThickness = 0;
        p.Visibility = e == Eye.Hidden ? Visibility.Collapsed : Visibility.Visible;
        switch (e)
        {
            case Eye.Dot:
                var r = Skin == BuddySkin.Robot ? 1 : 5;
                p.Data = new RectangleGeometry(new Rect(-5, -5, 10, 10), r, r); p.Fill = White; break;
            case Eye.Happy: p.Data = GHappy; p.Stroke = White; p.StrokeThickness = 2.8; break;
            case Eye.Closed: p.Data = GClosed; p.Stroke = White; p.StrokeThickness = 2.8; break;
            case Eye.Squint: p.Data = new RectangleGeometry(new Rect(-5, -2, 10, 4), 2, 2); p.Fill = White; break;
            case Eye.Thin: p.Data = new RectangleGeometry(new Rect(-5, -1.5, 10, 3), 1.5, 1.5); p.Fill = White; break;
            case Eye.HalfLid: p.Data = new RectangleGeometry(new Rect(-5, -1, 10, 5), 2, 2); p.Fill = White; break;
            case Eye.Spiral: p.Data = GSpiral; p.Stroke = White; p.StrokeThickness = 1.6; break;
            case Eye.Heart: p.Data = GHeart; p.Fill = Pink; break;
            case Eye.ChevronR: p.Data = GChevR; p.Stroke = White; p.StrokeThickness = 2.4; break;
            case Eye.ChevronL: p.Data = GChevL; p.Stroke = White; p.StrokeThickness = 2.4; break;
        }
    }

    private void SetMouth(Mouth m)
    {
        _mouthShape = m;
        var p = _mouth;
        p.Fill = null; p.Stroke = null; p.StrokeThickness = 0;
        switch (m)
        {
            case Mouth.Line:
                if (Skin == BuddySkin.Robot)
                {
                    var grill = new GeometryGroup();
                    for (var i = 0; i < 5; i++) grill.Children.Add(new RectangleGeometry(new Rect(-12.5 + i * 5, -3, 3, 6)));
                    p.Data = grill;
                }
                else p.Data = new RectangleGeometry(new Rect(-12.5, -2.5, 25, 5), 2.5, 2.5);
                p.Fill = White; break;
            case Mouth.Smile: p.Data = GSmile; p.Stroke = White; p.StrokeThickness = 3; break;
            case Mouth.SmallSmile: p.Data = GSmallSmile; p.Stroke = White; p.StrokeThickness = 3; break;
            case Mouth.Frown: p.Data = GFrown; p.Stroke = White; p.StrokeThickness = 3; break;
            case Mouth.Oh: p.Data = new EllipseGeometry(new Point(0, 0), 4, 4); p.Stroke = White; p.StrokeThickness = 3; break;
            case Mouth.Small: p.Data = new RectangleGeometry(new Rect(-5, -2, 10, 4), 2, 2); p.Fill = White; break;
            case Mouth.Tiny: p.Data = new RectangleGeometry(new Rect(-4, -1.5, 8, 3), 1.5, 1.5); p.Fill = White; break;
            case Mouth.Flat: p.Data = new RectangleGeometry(new Rect(-6, -1.5, 12, 3), 1.5, 1.5); p.Fill = White; break;
            case Mouth.Wide: p.Data = new RectangleGeometry(new Rect(-8, -2, 16, 4), 2, 2); p.Fill = White; break;
            case Mouth.Yawn: p.Data = new RectangleGeometry(new Rect(-6, -8, 12, 16), 6, 6); p.Fill = White; break;
            case Mouth.Grin: p.Data = GGrin; p.Fill = White; break;
            case Mouth.Smirk:
                p.Data = new RectangleGeometry(new Rect(-6.5, -2, 13, 4), 2, 2)
                {
                    Transform = new TransformGroup { Children = { new RotateTransform(-10), new TranslateTransform(6, 0) } },
                };
                p.Fill = White; break;
            case Mouth.Gritted:
                var teeth = new GeometryGroup();
                for (var i = 0; i < 4; i++) teeth.Children.Add(new RectangleGeometry(new Rect(-8 + i * 4.2, -3.5, 3.2, 7), 0.8, 0.8));
                p.Data = teeth; p.Fill = White; break;
            case Mouth.Wavy: p.Data = GWavy; p.Stroke = White; p.StrokeThickness = 2.4; break;
        }
    }

    private static Canvas BuildSkin(BuddySkin skin)
    {
        var c = new Canvas { Width = 50, Height = 50 };
        switch (skin)
        {
            case BuddySkin.Cat:
                c.Children.Add(Shape(G("M 7,9 L 11,-5 L 19,6 Z M 43,9 L 39,-5 L 31,6 Z"), White));
                c.Children.Add(Shape(G("M 10.5,5 L 11.6,0 L 15,5 Z M 39.5,5 L 38.4,0 L 35,5 Z"), CatPink));
                c.Children.Add(Shape(G("M 5,30 L -3,28.5 M 5,33 L -3,34.5 M 45,30 L 53,28.5 M 45,33 L 53,34.5"), null, Frozen(0xFF, 0xFF, 0xFF, 0xC0), 1.2));
                c.Children.Add(Shape(G("M 22.8,28.5 H 27.2 L 25,31 Z"), CatPink));
                break;
            case BuddySkin.Robot:
                c.Children.Add(Shape(G("M 25,8 V -2"), null, White, 2));
                var tip = Shape(new EllipseGeometry(new Point(25, -4), 3, 3), Red);
                tip.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(1, 0.2, TimeSpan.FromMilliseconds(600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }));
                c.Children.Add(tip);
                c.Children.Add(Shape(new RectangleGeometry(new Rect(-3, 16, 5, 10), 1.5, 1.5), Grey));
                c.Children.Add(Shape(new RectangleGeometry(new Rect(48, 16, 5, 10), 1.5, 1.5), Grey));
                break;
            case BuddySkin.Bear:
                foreach (var x in new[] { 8.0, 42.0 })
                {
                    c.Children.Add(Shape(new EllipseGeometry(new Point(x, 4), 6.5, 6.5), White));
                    c.Children.Add(Shape(new EllipseGeometry(new Point(x, 4), 3, 3), Brushes.Black));
                }
                c.Children.Add(Shape(new EllipseGeometry(new Point(25, 29.5), 3.2, 2.2), White));
                break;
        }
        return c;
    }

    private void Zee() =>
        Spawn(Text("z", 18 + Rng.Next(6), White), 40 + Rng.NextDouble() * 6, -6, 14, -30, 2200, fadeIn: 0.2);

    private void Sparkle() =>
        Spawn(Shape(GStar, White), -30 + Rng.NextDouble() * 70, -6 + Rng.NextDouble() * 50, 0, 0, 900, s0: 0.2, s1: 1, fadeIn: 0.4);

    /// <summary>Three stars circling the head (dizzy).</summary>
    private void Orbit()
    {
        var stars = new List<Path>();
        for (var i = 0; i < 3; i++)
        {
            var s = AddAcc(Shape(GStar, i == 1 ? Yellow : White), 19, -6);
            s.RenderTransform = new TranslateTransform();
            stars.Add(s);
        }
        var t0 = DateTime.UtcNow;
        Every(33, () =>
        {
            var t = (DateTime.UtcNow - t0).TotalSeconds;
            for (var i = 0; i < stars.Count; i++)
            {
                var a = t / 1.5 * 2 * Math.PI + i * 2.09;
                var tr = (TranslateTransform)stars[i].RenderTransform;
                tr.X = Math.Cos(a) * 22;
                tr.Y = Math.Sin(a) * 5;
                stars[i].Opacity = Math.Sin(a) > -0.3 ? 1 : 0.35;
            }
        });
    }

    private T AddAcc<T>(T el, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        _acc.Children.Add(el);
        return el;
    }

    /// <summary>A short-lived particle: drifts by (dx, dy), scales s0→s1,
    /// fades in then out, and removes itself.</summary>
    private void Spawn(FrameworkElement el, double x, double y, double dx, double dy, int ms,
        double s0 = 1, double s1 = 1, double rot = 0, double fadeIn = 0.2)
    {
        var scale = new ScaleTransform(s0, s0);
        var rotate = new RotateTransform();
        var move = new TranslateTransform();
        el.RenderTransform = new TransformGroup { Children = { scale, rotate, move } };
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.IsHitTestVisible = false;
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        _fx.Children.Add(el);

        var d = Ms(ms);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        if (dx != 0) move.BeginAnimation(TranslateTransform.XProperty, Slow(new DoubleAnimation(0, dx, d) { EasingFunction = ease }));
        if (dy != 0) move.BeginAnimation(TranslateTransform.YProperty, Slow(new DoubleAnimation(0, dy, d) { EasingFunction = ease }));
        if (s0 != s1)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Slow(new DoubleAnimation(s0, s1, d) { EasingFunction = ease }));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Slow(new DoubleAnimation(s0, s1, d) { EasingFunction = ease }));
        }
        if (rot != 0) rotate.BeginAnimation(RotateTransform.AngleProperty, Slow(new DoubleAnimation(-rot / 2, rot / 2, d)));

        // Mood particles (z's, tears, hearts) drift slowly: 24 fps is plenty.
        var fade = Slow(fadeIn <= 0 ? Frames(ms, (0, 1), (0.6, 1), (1, 0)) : Frames(ms, (0, 0), (fadeIn, 1), (Math.Max(fadeIn, 0.6), 1), (1, 0)));
        fade.Completed += (_, _) => _fx.Children.Remove(el);
        el.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>A confetti piece: bursts out, then falls.</summary>
    private void SpawnArc(FrameworkElement el, double x, double y, double dx, double dy, double fall, int ms)
    {
        var rotate = new RotateTransform();
        var move = new TranslateTransform();
        el.RenderTransform = new TransformGroup { Children = { rotate, move } };
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        _fx.Children.Add(el);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, Ms(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        move.BeginAnimation(TranslateTransform.YProperty, Frames(ms, (0, 0), (0.5, dy), (1, dy + fall)));
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360 + Rng.Next(180), Ms(ms)));
        var fade = Frames(ms, (0, 1), (0.6, 1), (1, 0));
        fade.Completed += (_, _) => _fx.Children.Remove(el);
        el.BeginAnimation(OpacityProperty, fade);
    }

    private void Hop(double height, int ms, int times = 1) =>
        _headMove.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimationUsingKeyFrames
            {
                Duration = Ms(ms),
                RepeatBehavior = new RepeatBehavior(times),
                KeyFrames =
                {
                    new EasingDoubleKeyFrame(-height, KeyTime.FromPercent(0.4), new QuadraticEase { EasingMode = EasingMode.EaseOut }),
                    new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }),
                },
            });

    private static void Animate(Animatable target, DependencyProperty prop, double from, double to, int ms,
        bool autoReverse = false, bool forever = false, bool hold = false)
    {
        var a = new DoubleAnimation(from, to, Ms(ms))
        {
            AutoReverse = autoReverse,
            RepeatBehavior = forever ? RepeatBehavior.Forever : new RepeatBehavior(1),
            FillBehavior = hold || !autoReverse ? FillBehavior.HoldEnd : FillBehavior.Stop,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        target.BeginAnimation(prop, forever ? Slow(a) : a);
    }

    /// <summary>
    /// Endless idle motion runs at <see cref="IdleFps"/>, not 60: the notch is a
    /// large see-through window that Windows copies back from the GPU on every
    /// redraw, so a 2 px head bob at 60 fps cost ~30% of a CPU core.
    /// </summary>
    private const int IdleFps = 24;
    private static T Slow<T>(T t) where T : Timeline
    {
        Timeline.SetDesiredFrameRate(t, IdleFps);
        return t;
    }

    private static void Keys(Animatable target, DependencyProperty prop, int ms, params (double At, double Value)[] frames) =>
        target.BeginAnimation(prop, Frames(ms, frames));

    private static DoubleAnimationUsingKeyFrames Frames(int ms, params (double At, double Value)[] frames)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = Ms(ms) };
        foreach (var (at, v) in frames)
            a.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromPercent(at), new SineEase { EasingMode = EasingMode.EaseInOut }));
        return a;
    }

    private void MoodEvery(int ms, Action a) => Loop(_moodTimers, ms, a);
    private void Every(int ms, Action a) => Loop(_reactTimers, ms, a);

    private static void Loop(List<DispatcherTimer> list, int ms, Action a)
    {
        a();
        var t = new DispatcherTimer { Interval = Ms(ms) };
        t.Tick += (_, _) => a();
        t.Start();
        list.Add(t);
    }

    private void After(int ms, Action a)
    {
        var t = new DispatcherTimer { Interval = Ms(ms) };
        t.Tick += (_, _) => { t.Stop(); a(); };
        t.Start();
        _reactTimers.Add(t);
    }

    private void EndIn(int ms)
    {
        _reactEnd?.Stop();
        _reactEnd = new DispatcherTimer { Interval = Ms(ms) };
        _reactEnd.Tick += (_, _) =>
        {
            _reactEnd!.Stop();
            StopAll(_reactTimers);
            _reacting = false;
            ApplyMood();
        };
        _reactEnd.Start();
    }

    private static void StopAll(List<DispatcherTimer> timers)
    {
        foreach (var t in timers) t.Stop();
        timers.Clear();
    }

    private static Path Shape(Geometry g, Brush? fill, Brush? stroke = null, double thickness = 0) => new()
    {
        Data = g, Fill = fill, Stroke = stroke, StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    private static Ellipse Dot(double d, Brush fill) => new() { Width = d, Height = d, Fill = fill };

    private static TextBlock Text(string s, double size, Brush fill) => new()
    {
        Text = s, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = fill,
    };

    private static double CaptionWidth(string? c)
    {
        if (string.IsNullOrEmpty(c)) return 0;
        var ft = new FormattedText(c, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            11.5, Brushes.White, 1.0);
        return Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 16;
    }

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static Geometry G(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    private static Brush Frozen(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
