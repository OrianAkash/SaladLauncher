using GameLauncher.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace GameLauncher;

/// <summary>
/// Everything the launcher can be set to, on one page. Every change applies at once. Turbo and the FPS counter have a
/// page of their own: this one closes for it (Next) and MainWindow brings it back after. While new keys are being picked
/// for quick launch the shortcut is given up, so pressing the current one picks it again instead of opening the search
/// box over this page.
/// </summary>
public sealed partial class SettingsDialog : ContentDialog
{
    /// <summary>The page to open now that this one closed. None: it is really done.</summary>
    public enum Page { None, Turbo, Fps }

    private readonly Tray _tray;
    private readonly MainWindow _window;
    private bool _loading, _picking, _checking;

    public Page Next { get; private set; }

    /// <param name="toQuickLaunch">Opens at quick launch's rows, for when its shortcut was taken.</param>
    internal SettingsDialog(MainWindow window, Tray tray, bool toQuickLaunch)
    {
        (_window, _tray) = (window, tray);
        InitializeComponent();
        foreach (var minutes in ConsoleSettings.SleepChoices) SleepBox.Items.Add(new ComboBoxItem { Content = ConsoleSettings.SleepText(minutes) });
        VersionText.Text = $"Version {Updater.Version}";
        Show(UpdateNote, null);
        if (toQuickLaunch) Opened += ToQuickLaunch;
    }

    private void ToQuickLaunch(ContentDialog sender, ContentDialogOpenedEventArgs e)
    {
        Opened -= ToQuickLaunch; // not again on the way back from another page
        QuickHeader.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
        ShortcutButton.Focus(FocusState.Programmatic);
    }

    /// <summary>Shows what is set now: before the page opens, also on the way back from another one.</summary>
    public void Load()
    {
        Next = Page.None;
        // The whole page at once where the window has the room (a dialog stops at 756 by itself), and never edge to edge.
        Resources["ContentDialogMaxHeight"] = Math.Clamp(XamlRoot.Size.Height - 72, 400, 1240);
        _loading = true;
        var (console, quick) = (PcControls.Settings, QuickLaunch.Settings);
        SignInBox.SelectedIndex = Array.IndexOf(PcControls.SignInChoices, PcControls.AtSignIn);
        ConsoleSwitch.IsOn = console.StartInConsole;
        MinimizeSwitch.IsOn = WindowSettings.Current.MinimizeAfterLaunch;
        TraySwitch.IsOn = quick.StayInTray;
        TurboValue.Text = _window.TurboOn ? "On" : "Off";
        FpsValue.Text = FrameRate.Settings.On ? "On" : "Off";
        // Nothing hidden: nothing to show, so the row rests (but can always be turned back off).
        HiddenSwitch.IsOn = _window.ShowHidden;
        HiddenSwitch.IsEnabled = _window.ShowHidden || _window.HasHidden;
        HiddenLabel.Opacity = HiddenSwitch.IsEnabled ? 1 : 0.4;
        OnSwitch.IsOn = quick.On;
        SoundsSwitch.IsOn = console.Sounds;
        MusicSwitch.IsOn = console.Music;
        VibrationSwitch.IsOn = console.Vibration;
        AnimationSwitch.IsOn = console.StartupAnimation;
        IdleSwitch.IsOn = console.IdleScreen;
        SleepBox.SelectedIndex = Array.IndexOf(ConsoleSettings.SleepChoices, console.SleepAfter);
        _loading = false;
        Take();
        ShowTrayNote();
        ShowUpdate();
    }

    /// <summary>A line under a group, only while there is something to say.</summary>
    private static void Show(TextBlock note, string? text)
    {
        note.Text = text ?? "";
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- Switches and lists ----------

    private void Switch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var toggle = (ToggleSwitch)sender;
        if (toggle == MinimizeSwitch)
        {
            WindowSettings.Current.MinimizeAfterLaunch = toggle.IsOn;
            WindowSettings.Save();
        }
        else if (toggle == HiddenSwitch) _window.ShowHidden = toggle.IsOn;
        else if (toggle == TraySwitch || toggle == OnSwitch)
        {
            (QuickLaunch.Settings.StayInTray, QuickLaunch.Settings.On) = (TraySwitch.IsOn, OnSwitch.IsOn);
            QuickLaunch.SaveSettings();
            _picking = false;
            Take();
            ShowTrayNote();
        }
        else
        {
            var console = PcControls.Settings;
            console.StartInConsole = ConsoleSwitch.IsOn;
            console.Sounds = UiSound.On = SoundsSwitch.IsOn;
            console.Music = MusicSwitch.IsOn;
            console.Vibration = VibrationSwitch.IsOn;
            console.StartupAnimation = AnimationSwitch.IsOn;
            console.IdleScreen = IdleSwitch.IsOn;
            PcControls.SaveSettings();
        }
    }

    private void SignInBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SignInBox.SelectedIndex < 0) return;
        PcControls.AtSignIn = PcControls.SignInChoices[SignInBox.SelectedIndex];
    }

    private void SleepBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SleepBox.SelectedIndex < 0) return;
        PcControls.Settings.SleepAfter = ConsoleSettings.SleepChoices[SleepBox.SelectedIndex];
        PcControls.SaveSettings();
    }

    private void ShowTrayNote() => Show(TrayNote, TraySwitch.IsOn || !OnSwitch.IsOn ? null : "The quick launch shortcut only works while Salad Launcher is open");

    // ---------- Pages of their own ----------

    private void TurboRow_Click(object sender, RoutedEventArgs e) => Open(Page.Turbo);
    private void FpsRow_Click(object sender, RoutedEventArgs e) => Open(Page.Fps);

    private void Open(Page page)
    {
        Next = page;
        Hide();
    }

    // ---------- Quick launch's shortcut ----------

    /// <summary>Takes the shortcut in the settings and shows how that went.</summary>
    private void Take()
    {
        var settings = QuickLaunch.Settings;
        var took = _tray.SetShortcut(settings.On ? settings.Shortcut : null);
        ShortcutButton.IsEnabled = settings.On;
        ShortcutLabel.Opacity = settings.On ? 1 : 0.4;
        ShowKeys(settings.Shortcut.ToString());
        Show(ShortcutNote, took ? null : $"Another app already uses {settings.Shortcut}, so pick another one");
    }

    private void ShowKeys(string text)
    {
        ShortcutButton.Content = text;
        AutomationProperties.SetName(ShortcutButton, $"Shortcut, {text}");
    }

    private void ShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_picking) return;
        _picking = true;
        _tray.SetShortcut(null);
        ShowKeys("Press keys");
        Show(ShortcutNote, "Hold Ctrl or Alt and press a key");
    }

    private void ShortcutButton_LostFocus(object sender, RoutedEventArgs e) => StopPicking();

    private void StopPicking()
    {
        if (!_picking) return;
        _picking = false;
        Take();
    }

    private void ShortcutButton_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_picking) return;
        e.Handled = true; // Enter, Space and Esc too: none of them may press the button or close the page now
        var modifiers = (Held(VirtualKey.Control) ? Shortcut.Ctrl : 0) | (Held(VirtualKey.Menu) ? Shortcut.Alt : 0)
                      | (Held(VirtualKey.Shift) ? Shortcut.Shift : 0);
        if (e.Key == VirtualKey.Escape && modifiers == 0) { StopPicking(); return; }
        var picked = new Shortcut(modifiers, (uint)e.Key);
        if (!picked.IsUsable) return; // still holding the first keys down, or a key with nothing held
        if (!_tray.SetShortcut(picked))
        {
            Show(ShortcutNote, $"Another app already uses {picked}, so press another one");
            return;
        }
        _picking = false;
        QuickLaunch.Settings.Shortcut = picked;
        QuickLaunch.SaveSettings();
        Take();
        // Alt + Space also opens the window's own menu (Move, Size, Close), handled or not: closed again right after.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Native.EndMenu());
    }

    private static bool Held(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ---------- Updates ----------

    /// <summary>The button checks, and restarts once an update is in. Gone in a copy that can't update itself.</summary>
    private void ShowUpdate()
    {
        UpdateButton.Content = _window.UpdateReady is { } ready ? $"Restart to update to {ready}" : _checking ? "Checking" : "Check for updates";
        UpdateButton.IsEnabled = !_checking;
        UpdateButton.Visibility = Updater.IsInstalled == false ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window.UpdateReady is not null)
        {
            Hide();
            _window.RestartToUpdate();
            return;
        }
        _checking = true;
        Show(UpdateNote, null);
        ShowUpdate();
        var state = await _window.CheckForUpdate(percent => DispatcherQueue.TryEnqueue(() => { if (_checking) UpdateButton.Content = $"Downloading {percent}%"; }));
        _checking = false;
        Show(UpdateNote, state switch
        {
            Updater.State.Ready => null,
            Updater.State.UpToDate => "You have the newest version",
            Updater.State.NotInstalled => "This copy can't update itself, updates come with the installed launcher",
            _ => "Could not check for updates, try again when you are online",
        });
        ShowUpdate();
        UpdateNote.StartBringIntoView(); // it is below the row, maybe off the page
    }
}
