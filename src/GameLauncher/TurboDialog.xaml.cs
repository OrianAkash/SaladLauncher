using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace GameLauncher;

/// <summary>
/// Turbo's choices as rows with switches: the power plan, services from Turbo's fixed list, slowing down the
/// other open apps, closing the launchers a game doesn't need, and the apps open now that Turbo may close, with a window or
/// only in the tray (plus any picked before that aren't open at the moment). Cancel changes nothing.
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
        _launchers = AddRow(LauncherGroup, "Other game launchers", !settings.KeepLaunchers);

        var open = Turbo.OpenApps();
        var remembered = settings.Apps.Where(p => !open.Any(o => o.Path.Equals(p, StringComparison.OrdinalIgnoreCase)) && File.Exists(p))
                                      .Select(p => new Turbo.OpenApp(p, Turbo.AppName(p)));
        foreach (var app in open.Concat(remembered))
        {
            var icon = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            _ = ShowIconAsync(icon, app.Path);
            _apps.Add((AddRow(AppGroup, app.Name, settings.Apps.Contains(app.Path, StringComparer.OrdinalIgnoreCase), icon), app.Path));
        }
        if (_apps.Count == 0)
            NoApps.Visibility = Visibility.Visible;
        PrimaryButtonClick += (_, _) => Save();
    }

    /// <summary>One row of a group: an optional icon, the name, and a switch at the end, with a divider above.</summary>
    private ToggleSwitch AddRow(StackPanel group, string name, bool on, FrameworkElement? icon = null)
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
        if (icon is not null) row.Children.Add(icon);

        // Set here, not from a Style in the dialog's resources: under Native AOT that lookup can't be cast.
        var text = new TextBlock
        {
            Text = name,
            FontFamily = RowFont,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10),
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var toggle = new ToggleSwitch
        {
            IsOn = on,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Width = 40, // just the switch: its empty label area would widen the focus ring past the row
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, name);
        toggle.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(toggle);

        group.Children.Add(row);
        return toggle;
    }

    /// <summary>The app's own icon, as File Explorer shows it. Left empty if Windows has none to give.</summary>
    private static async Task ShowIconAsync(Image image, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 40, ThumbnailOptions.ResizeThumbnail);
            var bitmap = new BitmapImage { DecodePixelWidth = 40 };
            await bitmap.SetSourceAsync(thumb);
            image.Source = bitmap;
        }
        catch (Exception) { }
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
