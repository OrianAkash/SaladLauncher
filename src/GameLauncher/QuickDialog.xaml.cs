using GameLauncher.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace GameLauncher;

/// <summary>
/// Quick launch's settings: the shortcut and its keys, and when the launcher is around to hear it. Every change
/// applies at once. While new keys are being picked the shortcut is given up, so pressing the current one picks it
/// again instead of opening the search box over this page.
/// </summary>
public sealed partial class QuickDialog : ContentDialog
{
    private readonly Tray _tray;
    private bool _loading = true, _picking;

    internal QuickDialog(Tray tray)
    {
        _tray = tray;
        InitializeComponent();
        var settings = QuickLaunch.Settings;
        OnSwitch.IsOn = settings.On;
        TraySwitch.IsOn = settings.StayInTray;
        StartSwitch.IsOn = PcControls.AtSignIn == PcControls.SignIn.Tray;
        Take();
        ShowTrayNote();
        _loading = false;
    }

    private void OnSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        QuickLaunch.Settings.On = OnSwitch.IsOn;
        QuickLaunch.SaveSettings();
        _picking = false;
        Take();
    }

    /// <summary>Takes the shortcut in the settings and shows how that went.</summary>
    private void Take()
    {
        var settings = QuickLaunch.Settings;
        var took = _tray.SetShortcut(settings.On ? settings.Shortcut : null);
        ShortcutButton.IsEnabled = settings.On;
        ShortcutRow.Opacity = settings.On ? 1 : 0.4;
        ShortcutButton.Content = settings.Shortcut.ToString();
        ShowNote(ShortcutNote, took ? null : $"Another app already uses {settings.Shortcut}, so pick another one");
    }

    /// <summary>A line under a group, only while there is something to say.</summary>
    private static void ShowNote(TextBlock note, string? text)
    {
        note.Text = text ?? "";
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShortcutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_picking) return;
        _picking = true;
        _tray.SetShortcut(null);
        ShortcutButton.Content = "Press keys";
        ShowNote(ShortcutNote, "Hold Ctrl or Alt and press a key");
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
            ShowNote(ShortcutNote, $"Another app already uses {picked}, so press another one");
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

    private void TraySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        QuickLaunch.Settings.StayInTray = TraySwitch.IsOn;
        QuickLaunch.SaveSettings();
        ShowTrayNote();
    }

    private void StartSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        PcControls.AtSignIn = StartSwitch.IsOn ? PcControls.SignIn.Tray : PcControls.SignIn.Nothing;
    }

    private void ShowTrayNote() => ShowNote(TrayNote, TraySwitch.IsOn ? null : "The shortcut only works while Salad Launcher is open");
}
