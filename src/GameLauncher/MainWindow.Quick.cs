using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>
/// Quick launch from the window's side: the tray icon, the shortcut, and what closing the window means.
/// - Closing the window keeps the launcher in the tray (unless that is turned off), with everything it was doing:
///   Turbo and the FPS counter carry on, and the shortcut keeps working. Quit in the tray menu ends it.
/// - The shortcut opens the search box (QuickWindow) over whatever is on screen. It is made on the first press, or
///   shortly after the launcher starts, whichever comes first, so a press never waits for it.
/// - The library is read again (a few hundredths of a second) when the window or the search box comes up after a while,
///   so a game installed meanwhile is there.
/// </summary>
public sealed partial class MainWindow
{
    private Tray? _tray;
    private QuickWindow? _quick;
    private bool _quitting;
    private DateTime _lastScan;

    private void SetUpQuickLaunch()
    {
        _tray = new Tray();
        _tray.OpenAsked += () => ComeUp();
        _tray.ConsoleAsked += () => ComeUp(console: true);
        _tray.QuickAsked += ToggleQuick;
        _tray.QuitAsked += Quit;
        _tray.Woke += () => LookSoon(4000);
        AppWindow.Closing += OnClosing;

        AtStart(async () =>
        {
            if (!TakeShortcut())
            {
                var title = $"Another app already uses {QuickLaunch.Settings.Shortcut}";
                if (AppWindow.IsVisible)
                    ShowToast(title, "Pick another shortcut for quick launch", InfoBarSeverity.Warning, undo: () => _ = ShowQuickSettingsAsync(), action: "Change");
                else _tray?.Notify(title, "Pick another shortcut in the gear menu under Quick launch");
            }
            await Task.Delay(1500); // after the first frame, the scan and its pictures
            if (QuickLaunch.Settings.On && !_quitting) MakeQuick();
        });
    }

    private bool TakeShortcut()
    {
        var settings = QuickLaunch.Settings;
        var took = _tray?.SetShortcut(settings.On ? settings.Shortcut : null) ?? false;
        if (!took) App.Note($"quick launch: {settings.Shortcut} is taken by another app");
        return took;
    }

    // ---------- The tray ----------

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_quitting || !QuickLaunch.Settings.StayInTray)
        {
            Leave();
            return;
        }
        e.Cancel = true;
        await LeaveConsoleAsync(); // comes back as the desktop window
        SavePlace();
        AppWindow.Hide();
        App.Note("window closed to the tray");
        if (QuickLaunch.Settings.ToldAboutTray) return;
        QuickLaunch.Settings.ToldAboutTray = true;
        QuickLaunch.SaveSettings();
        _tray?.Notify("Salad Launcher is in the tray",
                      (QuickLaunch.Settings.On ? $"Press {QuickLaunch.Settings.Shortcut} to play a game from anywhere\n" : "") + "Right click its icon to quit");
    }

    /// <summary>The window, from wherever it is: the tray, minimized, or behind something. Out of the tray counts as a
    /// start: closing the window left the launcher there, and to the user it was closed.</summary>
    private void ComeUp(bool console = false)
    {
        console |= !AppWindow.IsVisible && PcControls.Settings.StartInConsole;
        _quick?.Close(giveBack: false);
        if (console && !AppWindow.IsVisible && Root.IsLoaded) EnterConsole(); // before it shows, or the desktop page flashes by first
        if (!AppWindow.IsVisible)
        {
            AppWindow.Show(true);
            MaximizeAsLeft(); // started in the tray: this is its first time on screen
        }
        if (IsMinimized && AppWindow.Presenter is OverlappedPresenter p) p.Restore(true);
        Activate();
        Native.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is null) SearchButton.Focus(FocusState.Pointer); // first time, after a start in the tray
        if (console)
        {
            if (Root.IsLoaded) EnterConsole();
            else Root.Loaded += (_, _) => EnterConsole(); // started in the tray: this is its first time on screen
        }
        RescanIfOld();
    }

    /// <summary>Ends the launcher, window or not.</summary>
    private void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Leave();
        Close();
    }

    /// <summary>What has to go with the launcher.</summary>
    private void Leave()
    {
        if (_tray is null) return;
        _quitting = true;
        SavePlace();
        _tray.Dispose();
        _tray = null;
        _quick?.CloseForGood(); // or the launcher would run on without a window
        _quick = null;
        if (_inConsole) DoNotDisturb.End().Wait(1000); // its guard would do it too, a moment later
        Playtime.Shutdown();
        FrameRate.Shutdown(); // the FPS counter goes with the launcher, and its session with it
        App.Note($"closed after {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds:0} s", wait: true);
    }

    private void RescanIfOld()
    {
        if (DateTime.Now - _lastScan > TimeSpan.FromMinutes(1)) _ = RescanAsync(quiet: true);
    }

    // ---------- The search box ----------

    private QuickWindow MakeQuick() => _quick ??= new QuickWindow(
        games: () => _games.Where(g => !g.Hidden).ToList(),
        play: game => LaunchAsync(game, quick: true));

    private void ToggleQuick()
    {
        if (_quitting) return;
        if (_quick is { IsOpen: true }) { _quick.Close(giveBack: true); return; }
        MakeQuick().Open();
        RescanIfOld();
    }

    private async void QuickSettings_Click(object sender, RoutedEventArgs e) => await ShowQuickSettingsAsync();

    private async Task ShowQuickSettingsAsync()
    {
        if (_dialogOpen || _tray is null) return;
        _dialogOpen = true;
        try { await new QuickDialog(_tray) { XamlRoot = Root.XamlRoot }.ShowAsync(); }
        finally { _dialogOpen = false; }
        TakeShortcut(); // closed in the middle of picking one: the old one is back
    }
}
