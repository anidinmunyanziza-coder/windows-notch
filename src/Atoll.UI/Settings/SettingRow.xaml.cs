using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Atoll.Core.Contracts;
using Key = System.Windows.Input.Key;

namespace Atoll.UI.Settings;

/// <summary>One settings row: label, optional hint, and the editor its
/// <see cref="SettingKind"/> calls for. Writes straight to ISettingsService,
/// which applies the change live.</summary>
public partial class SettingRow : UserControl
{
    private const string PickApp = "\0pick";

    private readonly ISettingsService _settings;
    private bool _loading;

    public SettingItem Item { get; }

    public SettingRow(ISettingsService settings, SettingItem item)
    {
        _settings = settings;
        Item = item;
        InitializeComponent();

        Label.Text = item.Label;
        if (item.Hint is not null)
        {
            Hint.Text = item.Hint;
            Hint.Visibility = Visibility.Visible;
        }
        foreach (var editor in new FrameworkElement[] { Switch, Slider, Picker, Text })
            AutomationProperties.SetName(editor, item.Key);

        _loading = true;
        switch (item.Kind)
        {
            case SettingKind.Toggle:
                Switch.Visibility = Visibility.Visible;
                Switch.IsChecked = settings.Get(item.Key, (bool)item.Default);
                break;

            case SettingKind.Slider:
                Slider.Visibility = SliderValue.Visibility = Visibility.Visible;
                Slider.Minimum = item.Min;
                Slider.Maximum = item.Max;
                Slider.SmallChange = item.Step;
                Slider.LargeChange = item.Step * 5;
                Slider.TickFrequency = item.Step;
                Slider.IsSnapToTickEnabled = true;
                Slider.Value = settings.Get(item.Key, Convert.ToDouble(item.Default));
                ShowSliderValue();
                break;

            case SettingKind.Choice:
                Picker.Visibility = Visibility.Visible;
                Picker.ItemsSource = item.Options;
                var current = settings.Get(item.Key, (string)item.Default).TrimStart('.');
                Picker.SelectedItem = item.Options!.FirstOrDefault(o => o.Value == current)
                                      ?? item.Options!.First(o => o.Value == (string)item.Default);
                break;

            case SettingKind.App:
                Picker.Visibility = Visibility.Visible;
                LoadApps(settings.Get(item.Key, (string)item.Default));
                break;

            case SettingKind.Text:
                Text.Visibility = Visibility.Visible;
                Text.Text = settings.Get(item.Key, (string)item.Default);
                break;
        }
        _loading = false;
    }

    public bool ShowSeparator
    {
        set => Separator.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Greys the row out while the toggle it depends on is off.</summary>
    public void SetAvailable(bool available)
    {
        IsEnabled = available;
        Opacity = available ? 1 : 0.4;
    }

    private void OnSwitch(object sender, RoutedEventArgs e)
    {
        if (!_loading) _settings.Set(Item.Key, Switch.IsChecked == true);
    }

    private void OnSlide(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        ShowSliderValue();
        if (Item.Integer) _settings.Set(Item.Key, (int)Math.Round(Slider.Value));
        else _settings.Set(Item.Key, Math.Round(Slider.Value, 3));
    }

    private void ShowSliderValue()
    {
        var format = Item.Step < 1 ? "0.0#" : "0";
        var unit = Item.Unit is "%" or "s" or "" ? Item.Unit : " " + Item.Unit;
        SliderValue.Text = Slider.Value.ToString(format, CultureInfo.CurrentCulture) + unit;
    }

    private void OnTextKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnTextCommit(sender, e);
    }

    private void OnTextCommit(object sender, RoutedEventArgs e)
    {
        var value = Text.Text.Trim();
        if (value.Length == 0) value = (string)Item.Default; // empty = back to default
        Text.Text = value;
        if (value != _settings.Get(Item.Key, (string)Item.Default))
            _settings.Set(Item.Key, value);
    }

    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Picker.SelectedItem is not SettingOption picked) return;
        if (Item.Kind == SettingKind.Choice)
        {
            _settings.Set(Item.Key, picked.Value);
            return;
        }

        if (picked.Value == PickApp)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"{Item.Label}: choose an app",
                Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd|All files|*.*",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                DereferenceLinks = false,
            };
            var chosen = dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
            _loading = true;
            LoadApps(chosen ?? _settings.Get(Item.Key, (string)Item.Default));
            _loading = false;
            if (chosen is null) return;
            _settings.Set(Item.Key, chosen);
            return;
        }
        _settings.Set(Item.Key, picked.Value);
    }

    /// <summary>Nothing / Default browser / the chosen app / Choose app….</summary>
    private void LoadApps(string current)
    {
        var options = new System.Collections.Generic.List<SettingOption>
        {
            new("", "Nothing"),
            new("browser", "New tab in default browser"),
        };
        if (current is not ("" or "browser"))
            options.Add(new SettingOption(current, AppName(current)));
        options.Add(new SettingOption(PickApp, "Choose app…"));
        Picker.ItemsSource = options;
        Picker.SelectedItem = options.First(o => o.Value == current);
        Picker.ToolTip = current is "" or "browser" ? null : current;
    }

    private static string AppName(string path)
    {
        try
        {
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
                && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
                return description;
        }
        catch { /* fall back to the file name */ }
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
