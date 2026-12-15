using System.Numerics;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// The FPS counter's settings: on or off, and which corner. Every change applies at once (there's nothing to
/// cancel), and turning it off mid game takes the counter away straight off. When Windows doesn't let the launcher
/// read frame timing yet, a row asks for it with one button that leads to Windows' own prompt.
/// </summary>
public sealed partial class FrameRateDialog : ContentDialog
{
    /// <summary>The counter's gap from the screen's corner, as in games (FrameOverlay) but at the picture's size.</summary>
    private const double Inset = 12;
    private readonly bool _animate;
    private readonly RadioButton[] _corners;
    private bool _loading = true;
    private bool _byPointer; // the last press on a corner was a click, so the counter may slide over

    public FrameRateDialog(ImageSource? art, bool animate)
    {
        InitializeComponent();
        _animate = animate;
        _corners = [TopLeft, TopRight, BottomLeft, BottomRight];
        ScreenArt.Source = art;

        var settings = FrameRate.Settings;
        ShowSwitch.IsOn = settings.On;
        _corners[(int)settings.Corner].IsChecked = true;
        foreach (var corner in _corners)
        {
            corner.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _byPointer = true), handledEventsToo: true);
            corner.PreviewKeyDown += (_, _) => _byPointer = false;
            corner.Loaded += (_, _) => SizeSlot(corner);
        }
        ShowEnabled();
        ShowPermission();
        _loading = false;
    }

    private FrameCorner Picked => (FrameCorner)Math.Max(0, Array.FindIndex(_corners, c => c.IsChecked == true));

    private void ShowSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        FrameRate.Settings.On = ShowSwitch.IsOn;
        FrameRate.SaveSettings();
        ShowEnabled();
        ShowPermission();
    }

    private void Corner_Checked(object sender, RoutedEventArgs e)
    {
        // A click slides the counter over; arrow keys and Windows' "Animation effects" off move it at once.
        PlaceChip(animate: !_loading && _byPointer && _animate);
        _byPointer = false;
        if (_loading) return;
        FrameRate.Settings.Corner = Picked;
        FrameRate.SaveSettings();
    }

    /// <summary>With the counter off, where it would go still shows, dimmed: it's kept for when it's back on.</summary>
    private void ShowEnabled()
    {
        var on = ShowSwitch.IsOn;
        PositionHeader.Opacity = on ? 1 : 0.4;
        PositionGroup.Opacity = on ? 1 : 0.4;
        foreach (var corner in _corners) corner.IsEnabled = on;
    }

    // ---------- The screen picture ----------

    private void Screen_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && Math.Abs(Screen.Height - e.NewSize.Width * 9 / 16) > 0.5)
            Screen.Height = Math.Round(e.NewSize.Width * 9 / 16); // a 16 to 9 screen at any width
        PlaceChip(animate: false);
    }

    private void Chip_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        foreach (var corner in _corners) SizeSlot(corner);
        PlaceChip(animate: false);
    }

    /// <summary>Each slot is the counter's size (it grows with Windows' text size, like the counter in games).</summary>
    private void SizeSlot(RadioButton corner)
    {
        if (Chip.ActualWidth <= 0 || MainWindow.FindNamed(corner, "Slot") is not { } slot) return;
        slot.Width = Chip.ActualWidth;
        slot.Height = Chip.ActualHeight;
        slot.Margin = new Thickness(Inset);
    }

    /// <summary>The counter in the picked corner: slides there after a click, else simply is there.</summary>
    private void PlaceChip(bool animate)
    {
        if (Screen.ActualWidth <= 0 || Chip.ActualWidth <= 0) return;
        var corner = Picked;
        var left = corner is FrameCorner.TopLeft or FrameCorner.BottomLeft;
        var top = corner is FrameCorner.TopLeft or FrameCorner.TopRight;
        var x = left ? Inset : Screen.ActualWidth - Inset - Chip.ActualWidth;
        var y = top ? Inset : Screen.ActualHeight - Inset - Chip.ActualHeight;
        // Interruptible: a second click mid slide turns it around from where it is.
        Chip.TranslationTransition = animate ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(320) } : null;
        Chip.Translation = new Vector3((float)x, (float)y, 0);
    }

    // ---------- Permission ----------

    private enum Need { Nothing, Ask, Declined, Failed, SignOut }

    private void ShowPermission(Need? after = null)
    {
        var need = !ShowSwitch.IsOn || FrameRate.HasAccess() ? Need.Nothing
                 : after ?? (FrameRate.Settings.SignOutPending ? Need.SignOut : Need.Ask);
        var visible = need == Need.Nothing ? Visibility.Collapsed : Visibility.Visible;
        PermissionLine.Visibility = visible;
        PermissionRow.Visibility = visible;
        PermissionText.Text = need switch
        {
            Need.SignOut => "Sign out of Windows and back in to finish",
            Need.Failed => "Windows didn't give the permission",
            _ => "Windows needs to let Salad Launcher see when games draw a frame",
        };
        PermissionButton.Visibility = need == Need.SignOut ? Visibility.Collapsed : Visibility.Visible;
        PermissionButton.IsEnabled = true;
    }

    private async void PermissionButton_Click(object sender, RoutedEventArgs e)
    {
        PermissionButton.IsEnabled = false;
        var result = await FrameRate.RequestAccessAsync();
        ShowPermission(result switch
        {
            FrameRate.Access.Granted => Need.Nothing,
            FrameRate.Access.SignOutNeeded => Need.SignOut,
            FrameRate.Access.Declined => Need.Declined,
            _ => Need.Failed,
        });
    }
}
