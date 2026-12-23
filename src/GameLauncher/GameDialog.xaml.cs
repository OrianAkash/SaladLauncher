using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>
/// One game's own settings: Turbo, the FPS counter and launch options. It only collects what was picked; MainWindow
/// puts it on the game when the page closes (there's nothing to cancel, like on the other settings pages).
/// </summary>
public sealed partial class GameDialog : ContentDialog
{
    private readonly Game _game;

    /// <summary>What was picked: null is Default (the Turbo switch, and the FPS counter's page).</summary>
    public bool? UseTurbo => Picked(TurboBox);
    public bool? ShowFps => Picked(FpsBox);

    /// <summary>The launch options for this launcher to pass on, or what the game had when they aren't up to it.</summary>
    public string? Options => OptionsBox.Visibility == Visibility.Collapsed ? Had(_game)
                            : string.IsNullOrWhiteSpace(OptionsBox.Text) ? null : OptionsBox.Text.Trim();

    /// <param name="turboOn">Where the Turbo switch is now, which is what Default comes to.</param>
    public GameDialog(Game game, bool turboOn)
    {
        InitializeComponent();
        _game = game;
        Heading.Text = game.Name;
        TurboDefault.Content = turboOn ? "Default (on)" : "Default (off)";
        FpsDefault.Content = FrameRate.Settings.On ? "Default (on)" : "Default (off)";
        TurboBox.SelectedIndex = Index(game.UseTurbo);
        FpsBox.SelectedIndex = Index(game.ShowFps);

        // Both follow the game by its folder; without one, neither can work.
        var follows = Turbo.GameFolder(game) is not null;
        TurboBox.IsEnabled = FpsBox.IsEnabled = follows;
        Note.Text = follows ? "Default follows the Turbo switch and the FPS counter page"
                            : "Salad Launcher can't tell when this game is running, so these two don't work for it";

        var options = GameLibrary.LaunchOptionsOf(game);
        OptionsBox.Text = Had(game) ?? "";
        Show(OptionsPanel, options != GameLibrary.LaunchOptions.None);
        Show(OptionsBox, options == GameLibrary.LaunchOptions.Here);
        Show(StoreGroup, options is GameLibrary.LaunchOptions.Steam or GameLibrary.LaunchOptions.Store);
        Show(SteamButton, options == GameLibrary.LaunchOptions.Steam);
        StoreText.Text = options == GameLibrary.LaunchOptions.Steam ? "Set in Steam, under Properties"
                                                                    : $"Set in {game.Source}, in the game's own settings";
    }

    private static string? Had(Game game) => game.IsAdded ? game.Arguments : game.UserArguments;

    // The rows' choices, in the order they are listed: Default, Always on, Always off.
    private static int Index(bool? own) => own switch { null => 0, true => 1, false => 2 };
    private static bool? Picked(ComboBox box) => box.SelectedIndex switch { 1 => true, 2 => false, _ => null };

    private static void Show(UIElement part, bool on) => part.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void FpsBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Permission.Want(FpsBox.IsEnabled && (ShowFps ?? FrameRate.Settings.On));

    private void SteamButton_Click(object sender, RoutedEventArgs e)
    {
        try { GameLibrary.OpenInSteam(_game); }
        catch (System.ComponentModel.Win32Exception ex) { App.Note($"could not open Steam: {ex.Message}"); }
    }
}
