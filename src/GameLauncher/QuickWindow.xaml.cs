using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GameLauncher;

/// <summary>
/// Quick launch's search box: opens over anything on the shortcut, with the games you played last already listed and
/// the first one picked, so the shortcut and Enter goes back to the last game. Type a few letters (QuickSearch), Enter
/// plays. Esc, the shortcut again or a click anywhere else puts it away and gives the front back to what you were doing.
/// The window is made once and then only shown and hidden, already filled for the next time, so it is there at once.
/// Nothing here is animated: it is a keyboard thing, used many times a day.
/// </summary>
public sealed partial class QuickWindow : Window
{
    private const double BoxWidth = 640;
    /// <summary>The field, its line, and six rows of 60 with 8 around them.</summary>
    private const double BoxHeight = 64 + 1 + 6 * 60 + 16;

    private readonly Func<List<Game>> _games;
    private readonly Func<Game, Task<string?>> _play;
    private readonly nint _window;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private Windows.UI.ViewManagement.AccessibilitySettings? _accessibility;

    private List<Game> _shown = [];
    private nint _before; // what was in front when it opened
    private bool _starting, _composing, _closed;

    public bool IsOpen { get; private set; }

    /// <param name="games">The library, played last first, without hidden games.</param>
    /// <param name="play">Starts a game. Returns what went wrong, or null.</param>
    internal QuickWindow(Func<List<Game>> games, Func<Game, Task<string?>> play)
    {
        (_games, _play) = (games, play);
        InitializeComponent();
        _window = WinRT.Interop.WindowNative.GetWindowHandle(this);

        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        Native.KeepOutOfTaskbar(_window);
        Native.RoundCorners(_window);

        try { _accessibility = new(); }
        catch (Exception) { } // not available: the XAML theme still follows Windows
        Activated += (_, e) =>
        {
            // Clicked somewhere else. While a game starts it stays: Windows may be asking for Turbo's permission.
            if (e.WindowActivationState == WindowActivationState.Deactivated && !_starting) Close(giveBack: false);
        };
        AppWindow.Closing += (_, e) =>
        {
            if (_closed) return;
            e.Cancel = true; // Alt+F4 puts it away like Esc
            Close(giveBack: true);
        };
        Fill();
    }

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = true;
        _before = Native.InFront();
        ApplyBackdrop();
        Fill();
        Place();
        Activate();
        Native.BringToFront(_window);
        SearchBox.Focus(FocusState.Keyboard);
    }

    /// <param name="giveBack">Puts the window that was in front before back there. Not when something else was
    /// clicked, or a game is starting.</param>
    public void Close(bool giveBack)
    {
        if (!IsOpen) return;
        IsOpen = false;
        if (giveBack && _before != 0) Native.GiveFront(_before); // first: hiding the window in front lets Windows pick any
        AppWindow.Hide();
        SearchBox.Text = "";
        Fill(); // ready for the next time
    }

    public void CloseForGood()
    {
        _closed = true;
        IsOpen = false;
        Close();
    }

    /// <summary>The library changed (a scan): the same game stays picked.</summary>
    public void GamesChanged() => Fill(keep: true);

    // ---------- Where and how it shows ----------

    /// <summary>On the screen the mouse is on, in the middle and a little high, where the eye already is.</summary>
    private void Place()
    {
        var (x, y, scale) = Native.Cursor();
        var area = DisplayArea.GetFromPoint(new(x, y), DisplayAreaFallback.Nearest).WorkArea;
        int width = (int)Math.Round(BoxWidth * scale), height = (int)Math.Round(BoxHeight * scale);
        int left = area.X + (area.Width - width) / 2, top = area.Y + (area.Height - height) * 3 / 10;
        // Moved first: coming from a screen with another scaling, Windows resizes it on the way.
        AppWindow.Move(new(left, top));
        // Windows keeps an invisible edge around it, which is not to be cut off the rows.
        int edgeX = AppWindow.Size.Width - AppWindow.ClientSize.Width, edgeY = AppWindow.Size.Height - AppWindow.ClientSize.Height;
        AppWindow.MoveAndResize(new(left - edgeX / 2, top, width + edgeX, height + edgeY));
    }

    private void ApplyBackdrop()
    {
        if (_uiSettings.AdvancedEffectsEnabled && _accessibility?.HighContrast != true)
        {
            if (SystemBackdrop is not FrostedBackdrop) SystemBackdrop = new FrostedBackdrop();
            Root.Background = null;
        }
        else
        {
            SystemBackdrop = null;
            Root.Background = new SolidColorBrush(FrostedBackdrop.Solid);
        }
    }

    // ---------- Searching ----------

    private void Fill(bool keep = false)
    {
        var picked = keep ? (List.SelectedItem as Game)?.Id : null;
        var games = _games();
        var q = SearchBox.Text.Trim();
        Hint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _shown = QuickSearch.Find(games, g => g.Name, q);
        List.ItemsSource = new GameCollection(_shown);
        Pick(Math.Max(0, picked is null ? 0 : _shown.FindIndex(g => g.Id == picked)));

        if (_shown.Count > 0) ShowMessage(null);
        else if (games.Count == 0) ShowMessage("No games found yet", "Open Salad Launcher to add one");
        else ShowMessage($"Nothing matches “{q}”");
    }

    private void ShowMessage(string? title, string? body = null)
    {
        Message.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        List.Visibility = title is null ? Visibility.Visible : Visibility.Collapsed;
        MessageTitle.Text = title ?? "";
        MessageBody.Text = body ?? "";
        MessageBody.Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsOpen) Fill();
    }

    private void Pick(int index)
    {
        if (index < 0 || index >= _shown.Count) return;
        List.SelectedIndex = index;
        List.ScrollIntoView(_shown[index]);
        // The keyboard stays in the field, so Narrator is told what Enter would play.
        if (IsOpen && AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged))
            FrameworkElementAutomationPeer.FromElement(SearchBox)?.RaiseNotificationEvent(
                AutomationNotificationKind.ItemAdded, AutomationNotificationProcessing.MostRecent, _shown[index].Name, "picked");
    }

    // Japanese/Chinese/Korean input methods use these keys to choose and confirm a word.
    private void SearchBox_TextCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;
    private void SearchBox_TextCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_composing) return;
        switch (e.Key)
        {
            case VirtualKey.Down: Pick(List.SelectedIndex + 1); break;
            case VirtualKey.Up: Pick(List.SelectedIndex - 1); break;
            case VirtualKey.Enter:
                if (!e.KeyStatus.WasKeyDown && List.Visibility == Visibility.Visible && List.SelectedItem is Game game) Play(game);
                break;
            case VirtualKey.Escape: Close(giveBack: true); break;
            case VirtualKey.Tab: break; // the field is the only stop
            default: return;
        }
        e.Handled = true;
    }

    private void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Game game) Play(game);
    }

    /// <summary>Stays up until the game has been started: Windows only shows Turbo's permission prompt, and lets the
    /// game come to the front, for the app in front. If it doesn't start, says why.</summary>
    private async void Play(Game game)
    {
        if (_starting) return;
        _starting = true;
        string? error;
        try { error = await _play(game); }
        finally { _starting = false; }
        if (error is null) Close(giveBack: false);
        else ShowMessage($"Could not launch {game.Name}", error);
    }
}
