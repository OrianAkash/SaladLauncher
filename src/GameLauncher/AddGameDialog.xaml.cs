using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace GameLauncher;

/// <summary>
/// Add or edit a game the scanners can't find. It only collects what the user entered; MainWindow
/// saves it (and copies the art), so Cancel never changes anything.
/// </summary>
public sealed partial class AddGameDialog : ContentDialog
{
    private static readonly string[] ProgramTypes = [".exe", ".lnk", ".url", ".bat", ".cmd"];
    private static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    private readonly WindowId _windowId;
    private readonly HashSet<string> _inLibrary;
    private List<GameLibrary.StartMenuEntry> _startMenu = [];
    private bool _nameTyped;      // the user wrote a name: stop filling it in from the program
    private bool _fillingName;
    private readonly Game? _editing;
    /// <summary>Editing a game a launcher found: it starts the way its launcher says, so only its name and
    /// pictures are yours to change, and Reset goes back to the launcher's.</summary>
    private readonly bool _found;
    private CancellationTokenSource? _suggesting;
    private SteamMatch? _picked;

    /// <summary>The program, shortcut or link to start.</summary>
    public string Target => PathBox.Text.Trim().Trim('"');
    public string GameName => NameBox.Text.Trim();
    public string? Arguments => string.IsNullOrWhiteSpace(ArgsBox.Text) ? null : ArgsBox.Text.Trim();
    /// <summary>The Steam game picked from the suggestions, as long as the name is still its name.</summary>
    public uint? SteamAppId => _picked is { } m && m.Name == GameName ? m.AppId : null;

    /// <summary>Chosen art (a file to copy) or null for none. Only applied when the matching *Changed is true.</summary>
    public string? CoverPath { get; private set; }
    public string? BannerPath { get; private set; }
    public bool CoverChanged { get; private set; }
    public bool BannerChanged { get; private set; }
    /// <summary>A found game's picture went back to the launcher's own (Reset).</summary>
    public bool CoverReset { get; private set; }
    public bool BannerReset { get; private set; }

    public AddGameDialog(WindowId windowId, IEnumerable<Game> library, Game? editing = null)
    {
        InitializeComponent();
        _windowId = windowId;
        _editing = editing;
        _found = editing is { IsAdded: false };
        _inLibrary = library.Select(g => g.LaunchTarget).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!_found)
            Loaded += async (_, _) =>
            {
                _startMenu = await Task.Run(GameLibrary.StartMenuPrograms);
                FillStartMenu();
            };
        if (editing is null)
        {
            // Most games are in the Start menu: typing narrows that list down, and a path is for the few that aren't.
            Opened += (_, _) => StartMenuFilter.Focus(FocusState.Programmatic);
            return;
        }

        DialogTitle.Text = "Edit game";
        PrimaryButtonText = "Save";
        _nameTyped = true;
        PathBox.Text = editing.LaunchTarget;
        FillName(editing.Name);
        ArgsBox.Text = editing.Arguments ?? "";
        CoverPath = editing.CoverPath;
        BannerPath = editing.HeroPath;
        if (_found)
        {
            ProgramPanel.Visibility = ArgsPanel.Visibility = Visibility.Collapsed;
            Layout.ColumnDefinitions[0].Width = new GridLength(0);
            Layout.ColumnSpacing = 0;
            Layout.Width = 306;
            CoverRemove.Content = BannerRemove.Content = "Reset";
            AutomationProperties.SetName(CoverRemove, "Use the launcher's cover");
            AutomationProperties.SetName(BannerRemove, "Use the launcher's banner");
            ArtNote.Text = "Your own pictures replace the ones from " + editing.Source + ", and Reset brings those back";
        }
        ShowArt();
        UpdateCanSave();
    }

    // ---------- Program ----------

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(_windowId)
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            CommitButtonText = "Choose",
        };
        foreach (var type in ProgramTypes) picker.FileTypeFilter.Add(type);
        if (await picker.PickSingleFileAsync() is not { } result) return;
        StartMenuList.SelectedItem = null;
        PathBox.Text = result.Path;
    }

    private void PathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var problem = Problem(Target);
        PathProblem.Text = problem ?? "";
        PathProblem.Visibility = string.IsNullOrEmpty(problem) ? Visibility.Collapsed : Visibility.Visible;
        if (problem is null && !_nameTyped && File.Exists(Target)) FillName(GameLibrary.GuessName(Target));
        UpdateCanSave();
    }

    /// <summary>Null when the target can be started; "" when there's nothing to say yet.</summary>
    private static string? Problem(string target)
    {
        if (target.Length == 0) return "";
        if (IsLink(target)) return null;
        if (!Path.IsPathFullyQualified(target)) return "Use the full path, starting with the drive, like C:\\Games";
        return File.Exists(target) ? null : "There's no file at that path";
    }

    /// <summary>steam://, com.epicgames.launcher:// and the like. Drive letters parse as file URIs, so they don't count.</summary>
    private static bool IsLink(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Scheme.Length > 1;

    // ---------- Start menu ----------

    private void FillStartMenu()
    {
        var q = StartMenuFilter.Text.Trim();
        StartMenuList.Items.Clear();
        foreach (var entry in _startMenu)
        {
            if (_inLibrary.Contains(entry.Path)) continue;
            if (q.Length > 0 && QuickSearch.Rank(entry.Name, q) is null
                             && !entry.Folder.Contains(q, StringComparison.CurrentCultureIgnoreCase)) continue;

            var row = new StackPanel { Padding = new Thickness(0, 6, 0, 6) };
            row.Children.Add(new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.Clip });
            if (entry.Folder.Length > 0 && !entry.Folder.Equals(entry.Name, StringComparison.OrdinalIgnoreCase))
            {
                // Caption look without looking up app resources: under Native AOT, casting those throws.
                row.Children.Add(new TextBlock
                {
                    Text = entry.Folder,
                    TextTrimming = TextTrimming.Clip,
                    FontSize = 12,
                    Opacity = 0.6,
                });
            }
            var item = new ListViewItem { Content = row, Tag = entry };
            AutomationProperties.SetName(item, entry.Name);
            StartMenuList.Items.Add(item);
        }
    }

    private void StartMenuFilter_TextChanged(object sender, TextChangedEventArgs e) => FillStartMenu();

    /// <summary>Down goes into the list, and Enter takes its first program when none is picked.</summary>
    private void StartMenuFilter_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (StartMenuList.Items.Count == 0 || StartMenuList.SelectedIndex >= 0 && e.Key == VirtualKey.Enter) return;
        if (e.Key is not (VirtualKey.Down or VirtualKey.Enter)) return;
        if (StartMenuList.SelectedIndex < 0) StartMenuList.SelectedIndex = 0;
        if (e.Key == VirtualKey.Down) (StartMenuList.ContainerFromIndex(StartMenuList.SelectedIndex) as Control)?.Focus(FocusState.Keyboard);
        e.Handled = true;
    }

    private void StartMenuList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ((StartMenuList.SelectedItem as FrameworkElement)?.Tag is not GameLibrary.StartMenuEntry entry) return;
        if (!_nameTyped) FillName(entry.Name); // the Start menu name beats the file's own
        PathBox.Text = entry.Path;
    }

    // ---------- Name ----------

    private void FillName(string name)
    {
        _fillingName = true;
        NameBox.Text = name;
        _fillingName = false;
    }

    private void NameBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_fillingName) _nameTyped = NameBox.Text.Length > 0;
        LinkNote.Visibility = SteamAppId is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateCanSave();
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) _ = SuggestAsync(GameName);
    }

    /// <summary>Asks Steam for games with a close name once typing pauses. Never in the way: no answer, no list.</summary>
    private async Task SuggestAsync(string typed)
    {
        _suggesting?.Cancel();
        var cancel = (_suggesting = new CancellationTokenSource()).Token;
        if (typed.Length < 2) { NameBox.ItemsSource = null; return; }
        try { await Task.Delay(300, cancel); }
        catch (TaskCanceledException) { return; }
        var found = await ArtLibrary.SuggestAsync(typed, cancel);
        if (cancel.IsCancellationRequested || GameName != typed) return;
        // Only what you'd pick: the name exactly as typed isn't worth a list of one.
        NameBox.ItemsSource = found.Count == 0 || (found.Count == 1 && found[0].Name == typed) ? null : new MatchCollection(found);
    }

    /// <summary>Esc puts Steam's suggestions away, and without any it closes the window like it does everywhere else. On its
    /// own the box took it, and emptied the name.</summary>
    private void NameBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        _suggesting?.Cancel();
        if (NameBox.IsSuggestionListOpen) NameBox.IsSuggestionListOpen = false;
        else Hide();
    }

    private void NameBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SteamMatch m) _picked = m; // the box then puts its name in
    }

    private void NameBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is SteamMatch m) _picked = m;
        _suggesting?.Cancel();
        NameBox.ItemsSource = null;
        LinkNote.Visibility = SteamAppId is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateCanSave() =>
        IsPrimaryButtonEnabled = (_found || Problem(Target) is null) && GameName.Length > 0;

    // ---------- Art ----------

    private async Task<string?> PickImageAsync()
    {
        var picker = new FileOpenPicker(_windowId)
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            ViewMode = PickerViewMode.Thumbnail,
        };
        foreach (var type in ImageTypes) picker.FileTypeFilter.Add(type);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void ChooseCover_Click(object sender, RoutedEventArgs e)
    {
        if (await PickImageAsync() is not { } path) return;
        CoverPath = path;
        CoverChanged = true;
        CoverReset = false;
        ShowArt();
    }

    private async void ChooseBanner_Click(object sender, RoutedEventArgs e)
    {
        if (await PickImageAsync() is not { } path) return;
        BannerPath = path;
        BannerChanged = true;
        BannerReset = false;
        ShowArt();
    }

    /// <summary>Remove (a game you added), or Reset to the launcher's own picture (a game a launcher found).</summary>
    private void CoverRemove_Click(object sender, RoutedEventArgs e)
    {
        CoverPath = _found ? _editing!.ScannedCover : null;
        CoverChanged = true;
        CoverReset = _found;
        ShowArt();
    }

    private void BannerRemove_Click(object sender, RoutedEventArgs e)
    {
        BannerPath = _found ? _editing!.ScannedHero : null;
        BannerChanged = true;
        BannerReset = _found;
        ShowArt();
    }

    private void ShowArt()
    {
        CoverPreview.Source = Preview(CoverPath, 160);
        CoverHint.Visibility = Show(CoverPath is null);
        CoverRemove.Visibility = Show(CoverPath is not null && (!_found || Yours(CoverChanged, CoverReset, _editing!.UserCover)));

        BannerPreview.Source = Preview(BannerPath, 428);
        BannerHint.Visibility = Show(BannerPath is null);
        BannerRemove.Visibility = Show(BannerPath is not null && (!_found || Yours(BannerChanged, BannerReset, _editing!.UserBanner)));
    }

    /// <summary>A found game's picture on show is one you chose, so there is something to Reset.</summary>
    private static bool Yours(bool changed, bool reset, string? yours) => changed ? !reset : yours is not null;

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private static BitmapImage? Preview(string? path, int width) =>
        path is not null && Uri.TryCreate(path, UriKind.Absolute, out var uri)
            ? new BitmapImage { DecodePixelWidth = width, UriSource = uri }
            : null;
}
