using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>Asks for what the FPS counter needs from Windows, in place, and only once the counter is wanted.</summary>
public sealed partial class FpsPermission : UserControl
{
    private bool _wanted;

    public FpsPermission() => InitializeComponent();

    /// <summary>The counter was turned on or off on the page this row is on.</summary>
    public void Want(bool wanted)
    {
        _wanted = wanted;
        Show();
    }

    private enum Need { Nothing, Ask, Failed, SignOut }

    private void Show(Need? after = null)
    {
        var need = !_wanted || FrameRate.HasAccess() ? Need.Nothing
                 : after ?? (FrameRate.Settings.SignOutPending ? Need.SignOut : Need.Ask);
        Visibility = need == Need.Nothing ? Visibility.Collapsed : Visibility.Visible;
        Words.Text = need switch
        {
            Need.SignOut => "Sign out of Windows and back in to finish",
            Need.Failed => "Windows didn't give the permission",
            _ => "Windows needs to let Salad Launcher see when games draw a frame",
        };
        Continue.Visibility = need == Need.SignOut ? Visibility.Collapsed : Visibility.Visible;
        Continue.IsEnabled = true;
    }

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        Continue.IsEnabled = false;
        Show(await FrameRate.RequestAccessAsync() switch
        {
            FrameRate.Access.Granted => Need.Nothing,
            FrameRate.Access.SignOutNeeded => Need.SignOut,
            FrameRate.Access.Declined => Need.Ask, // "No" on the prompt: it can be asked again
            _ => Need.Failed,
        });
    }
}
