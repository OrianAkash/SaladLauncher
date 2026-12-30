using System.Runtime.InteropServices.WindowsRuntime;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher;

/// <summary>
/// Turbo's choices as rows with switches: the power plan, services from Turbo's fixed list, slowing down the
/// other open apps, closing the launchers a game doesn't need, and the apps open now that Turbo may close, with a window or
/// only in the tray (plus any picked before that aren't open at the moment). The ones in the tray that it never closes are
/// greyed out below, with the reason. Cancel changes nothing.
/// </summary>
public sealed partial class TurboDialog : ContentDialog
{
    private static readonly FontFamily RowFont = new("Segoe UI Variable Text");
    private readonly ToggleSwitch _power, _slow, _launchers;
    private readonly List<(ToggleSwitch Switch, string Name)> _services = [];
    private readonly List<(ToggleSwitch Switch, string Path)> _apps = [];

    public TurboDialog(bool turningOn)
    {
        InitializeComponent();
        if (turningOn) PrimaryButtonText = "Turn on Turbo";
        var settings = Turbo.Settings;

        var (plan, note) = Turbo.PowerChoice();
        _power = AddRow(PowerGroup, $"{plan ?? "High performance"} power plan", plan is not null && !settings.KeepPowerPlan);
        _power.IsEnabled = plan is not null;
        PowerNote.Text = note;

        foreach (var s in Turbo.Services)
            _services.Add((AddRow(ServiceGroup, s.Label, settings.Services.Contains(s.Name)), s.Name));

        _slow = AddRow(SlowGroup, "Other open apps", !settings.KeepAppSpeed);
        // The ones that are open, by name: they are next to the clock too, and people look for them among the apps below.
        _launchers = AddRow(LauncherGroup, "Other game launchers", !settings.KeepLaunchers, note: string.Join(", ", Turbo.OpenLaunchers()));

        foreach (var app in Turbo.AppList())
        {
            var icon = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            _ = ShowIconAsync(icon, app.Id);
            var picked = !app.Stays && settings.Apps.Contains(app.Id, StringComparer.OrdinalIgnoreCase);
            var toggle = AddRow(AppGroup, app.Name, picked, icon, app.Note, app.Stays);
            if (!app.Stays) _apps.Add((toggle, app.Id));
        }
        if (AppGroup.Children.Count == 0)
            NoApps.Visibility = Visibility.Visible;
        PrimaryButtonClick += (_, _) => Save();
    }

    /// <summary>One row of a group: an optional icon, the name with a note under it, and a switch at the end, with a divider
    /// above.</summary>
    /// <param name="stays">Not for the user to change: greyed out, and the note says why.</param>
    private ToggleSwitch AddRow(StackPanel group, string name, bool on, FrameworkElement? icon = null, string note = "", bool stays = false)
    {
        if (group.Children.Count > 0)
            group.Children.Add(new Border
            {
                Height = 1,
                Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
                Margin = new Thickness(icon is null ? 14 : 46, 0, 0, 0),
            });

        var row = new Grid { MinHeight = 44, Padding = new Thickness(14, 0, 14, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (icon is not null)
        {
            if (stays) icon.Opacity = 0.5;
            row.Children.Add(icon);
        }

        // Set here, not from a Style in the dialog's resources: under Native AOT that lookup can't be cast.
        var text = new TextBlock
        {
            Text = name,
            FontFamily = RowFont,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
        };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 10, 0, 10) };
        words.Children.Add(text);
        if (note.Length > 0)
            words.Children.Add(new TextBlock
            {
                Text = note,
                FontFamily = RowFont,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                Margin = new Thickness(0, 1, 0, 0),
            });
        if (stays) text.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        Grid.SetColumn(words, 1);
        row.Children.Add(words);

        var toggle = new ToggleSwitch
        {
            IsOn = on,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Width = 40, // just the switch: its empty label area would widen the focus ring past the row
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.IsEnabled = !stays;
        AutomationProperties.SetName(toggle, name);
        AutomationProperties.SetHelpText(toggle, note);
        toggle.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(toggle);

        group.Children.Add(row);
        return toggle;
    }

    /// <summary>The app's own icon. Left empty if Windows has none to give.</summary>
    private static async Task ShowIconAsync(Image image, string app)
    {
        const int size = 40; // sharp up to 200 percent
        try
        {
            if (await Task.Run(() => AppIcon.Read(app, size)) is not { } pixels) return;
            var bitmap = new WriteableBitmap(size, size);
            using (var to = bitmap.PixelBuffer.AsStream()) to.Write(pixels);
            image.Source = bitmap;
        }
        catch (Exception e) { App.Note($"no icon for {app}: {e.Message}"); } // the row is fine without
    }

    private void Save()
    {
        var settings = Turbo.Settings;
        if (_power.IsEnabled) settings.KeepPowerPlan = !_power.IsOn;
        settings.KeepAppSpeed = !_slow.IsOn;
        settings.KeepLaunchers = !_launchers.IsOn;
        settings.Services = _services.Where(s => s.Switch.IsOn).Select(s => s.Name).ToList();
        settings.Apps = _apps.Where(a => a.Switch.IsOn).Select(a => a.Path).ToList();
        settings.Chosen = true;
        Turbo.SaveSettings();
    }
}
