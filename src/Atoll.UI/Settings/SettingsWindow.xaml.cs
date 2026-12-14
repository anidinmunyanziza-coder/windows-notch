using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Atoll.Core.Contracts;

namespace Atoll.UI.Settings;

/// <summary>
/// macOS System Settings–style window over <see cref="SettingsCatalog"/>:
/// a sidebar of pages, each a stack of grouped cards. Every row writes through
/// ISettingsService, so changes apply to the notch immediately.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly ISettingsService _settings;
    private readonly Dictionary<string, SettingItem> _byKey;
    private readonly List<SettingRow> _rows = new();

    public SettingsWindow(ISettingsService settings)
    {
        _settings = settings;
        _byKey = SettingsCatalog.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Items)
            .ToDictionary(i => i.Key);

        InitializeComponent();

        SectionList.SelectionChanged += (_, _) => ShowPage(SectionList.SelectedItem as SettingsPage);
        SectionList.ItemsSource = SettingsCatalog.Pages;
        SectionList.SelectedIndex = 0;

        _settings.SettingChanged += OnSettingChanged;
        SourceInitialized += (_, _) => TryEnableDarkTitleBar();
    }

    private void ShowPage(SettingsPage? page)
    {
        if (page is null) return;
        PageTitle.Text = page.Title;
        PageSubtitle.Text = page.Subtitle;
        Groups.Children.Clear();
        _rows.Clear();

        foreach (var group in page.Groups)
        {
            if (group.Header is not null)
                Groups.Children.Add(new TextBlock
                {
                    Text = group.Header,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x8E, 0x93)),
                    Margin = new Thickness(4, 22, 0, 7),
                });

            var stack = new StackPanel();
            foreach (var item in group.Items)
            {
                var row = new SettingRow(_settings, item) { ShowSeparator = item != group.Items[^1] };
                _rows.Add(row);
                stack.Children.Add(row);
            }
            Groups.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x25)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x2F, 0x32)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, group.Header is null ? 18 : 0, 0, 0),
                Child = stack,
            });
        }

        UpdateAvailability();
        PageScroll.ScrollToTop();
    }

    private void OnSettingChanged(object? sender, SettingChangedEventArgs e)
    {
        if (_byKey.TryGetValue(e.Key, out var item) && item.Kind == SettingKind.Toggle)
            Dispatcher.BeginInvoke(UpdateAvailability);
    }

    private void UpdateAvailability()
    {
        foreach (var row in _rows)
            row.SetAvailable(IsAvailable(row.Item));
    }

    /// <summary>A row is usable when every toggle up its DependsOn chain is on.</summary>
    private bool IsAvailable(SettingItem item)
    {
        while (item.DependsOn is { } parentKey && _byKey.TryGetValue(parentKey, out var parent))
        {
            if (!_settings.Get(parentKey, (bool)parent.Default)) return false;
            item = parent;
        }
        return true;
    }

    private void TryEnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (19 on Windows 10 builds < 19041).
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));
        }
        catch { /* best effort — title bar stays light if DWM rejects it */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnClosed(EventArgs e)
    {
        _settings.SettingChanged -= OnSettingChanged;
        _ = _settings.SaveAsync();
        base.OnClosed(e);
    }
}
