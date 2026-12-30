using GameLauncher.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>
/// Updates (Services/Updater.cs). The installed launcher looks for a new release ten seconds after it starts, so
/// the first frame and the startup scan never share the PC with it, then every six hours while it stays open. A
/// new version downloads in the background; once it is in, the Update button fades into the top bar and a toast
/// says so once. Nothing installs until Update (or Restart on the toast) is pressed. While the launcher is
/// minimized or in the tray, or a game started from console mode has the screen, someone is probably playing: checks wait
/// until the window is back. In console mode the quick menu says it (ConsoleView.Pc.cs) instead of the toast.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan FirstUpdateCheck = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UpdateCheckEvery = TimeSpan.FromHours(6);
    private const string UpdateGlyph = "";

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _updateTimer;
    private bool _updateReady, _updateAnnounced, _updateCheckDue, _checkingForUpdate;
    private bool _windowActive = true;

    private bool IsMinimized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void SetUpUpdates()
    {
        UpdateButton.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        FrontChanged += active =>
        {
            _windowActive = active;
            if (active && !_inConsole && Interlocked.Exchange(ref _sayWhenBack, null) is { } say) say();
            if (!active) return;
            if (_updateCheckDue) _ = CheckForUpdateAsync(asked: false);
            AnnounceUpdate();
        };
        Root.Loaded += async (_, _) =>
        {
            await Task.Delay(FirstUpdateCheck);
            RequestUpdateCheck();
            _updateTimer = DispatcherQueue.CreateTimer();
            _updateTimer.Interval = UpdateCheckEvery;
            _updateTimer.Tick += (_, _) => RequestUpdateCheck();
            _updateTimer.Start();
        };
    }

    private void RequestUpdateCheck()
    {
        if (_updateReady || Updater.IsInstalled == false) return;
        var playing = _inConsole && (!_windowActive || _console is { Starting: true });
        if (IsMinimized || !AppWindow.IsVisible || playing) _updateCheckDue = true; // checked when the window comes back
        else _ = CheckForUpdateAsync(asked: false);
    }

    /// <param name="asked">From the menu: says what it found, even "nothing new". Otherwise it speaks only when a
    /// new version is ready.</param>
    private async Task CheckForUpdateAsync(bool asked)
    {
        _updateCheckDue = false;
        if (asked) ShowToast("Checking for updates", null, InfoBarSeverity.Informational, glyph: UpdateGlyph);
        if (_checkingForUpdate) return; // the check already running answers this one too
        _checkingForUpdate = true;
        var state = await Updater.CheckAsync();
        _checkingForUpdate = false;
        App.Note(state == Updater.State.Ready ? $"update: {Updater.ReadyVersion} ready" : $"update: {state}");

        switch (state)
        {
            case Updater.State.Ready:
                ShowUpdateButton();
                if (asked) _updateAnnounced = true;
                if (asked) ShowUpdateToast();
                else AnnounceUpdate();
                break;
            case Updater.State.UpToDate when asked:
                ShowToast("You have the newest version", null, InfoBarSeverity.Success);
                break;
            case Updater.State.Failed when asked:
                ShowToast("Could not check for updates", "Try again when you are online", InfoBarSeverity.Warning);
                break;
            case Updater.State.NotInstalled when asked:
                ShowToast("This copy can't update itself", "Updates come with the installed launcher", InfoBarSeverity.Informational);
                break;
        }
    }

    private void ShowUpdateButton()
    {
        if (_updateReady) return;
        _updateReady = true;
        UpdateButton.Opacity = 0;
        UpdateButton.Visibility = Visibility.Visible;
        LayoutToolbar(); // one more action: the names may need to fold
        _console?.UpdateIsReady();
        DispatcherQueue.TryEnqueue(() => UpdateButton.Opacity = 1); // fades in on the next frame
    }

    /// <summary>The toast, once per update, when someone is looking and no other toast is being read.</summary>
    private void AnnounceUpdate()
    {
        if (!_updateReady || _updateAnnounced || !_windowActive || IsMinimized || _inConsole) return; // console mode: told on the way back to the desktop
        if (_toastShown)
        {
            _afterToast = AnnounceUpdate; // after the one on screen
            return;
        }
        _updateAnnounced = true;
        ShowUpdateToast();
    }

    private void ShowUpdateToast() =>
        ShowToast("Update ready", null, InfoBarSeverity.Informational, undo: RestartToUpdate, action: "Restart", glyph: UpdateGlyph);

    private void UpdateButton_Click(object sender, RoutedEventArgs e) => RestartToUpdate();

    private void UpdateMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_updateReady) RestartToUpdate();
        else _ = CheckForUpdateAsync(asked: true);
    }

    /// <summary>Gear menu: the item restarts once an update is in, and is gone in a copy that can't update.</summary>
    private void RefreshUpdateMenuItem()
    {
        UpdateMenuItem.Text = _updateReady ? "Restart to update" : "Check for updates";
        UpdateMenuItem.Visibility = Updater.IsInstalled == false ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- Asked for in console mode ----------

    public string? UpdateReady => _updateReady ? Updater.ReadyVersion : null;

    public async Task<Updater.State> CheckForUpdate(Action<int> downloading)
    {
        _updateCheckDue = false;
        var state = await Updater.CheckAsync(downloading); // after one that is under way
        App.Note($"update: asked for, {(state == Updater.State.Ready ? $"{Updater.ReadyVersion} ready" : state)}");
        if (state == Updater.State.Ready) ShowUpdateButton();
        return state;
    }

    public void RestartToUpdate()
    {
        App.Note($"update: restarting into {Updater.ReadyVersion}", wait: true);
        try
        {
            if (!Updater.InstallAfterExit(toConsole: _inConsole)) return;
        }
        catch (Exception ex)
        {
            App.Note($"update: could not start, {ex.GetType().Name}: {ex.Message}");
            ShowToast("Could not start the update", Plain(ex.Message), InfoBarSeverity.Warning);
            return;
        }
        // Closed the normal way (the window's own closing steps run), then the updater swaps versions and
        // starts the new one. A Turbo session carries on: the new launcher picks it up on start.
        Quit();
    }
}
