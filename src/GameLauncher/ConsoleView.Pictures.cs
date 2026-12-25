using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher;

/// <summary>
/// Another cover or banner for a game with only a controller (Pictures on a game's page): the one it has by itself, the
/// one you have now, and Steam's (Services/ArtLibrary.Choices.cs). A takes one at once, the way Edit on the desktop does.
/// The pictures you tried and left are thrown away when the page closes, so you can go back to any of them until then.
/// </summary>
public sealed partial class ConsoleView
{
    /// <summary>One picture to pick.</summary>
    private sealed class PickTile(ArtLibrary.Choice? choice, string? file, bool automatic = false)
    {
        public ArtLibrary.Choice? Choice { get; } = choice;
        /// <summary>The game's own copy of it. Steam's have one once they were picked, the automatic one never.</summary>
        public string? File { get; set; } = file;
        public bool Automatic { get; } = automatic;
        // On screen
        public Border? Ring, Mark;
    }

    /// <summary>The covers, or the banners.</summary>
    private sealed class PickList(bool banner)
    {
        public bool Banner { get; } = banner;
        public List<PickTile> Tiles { get; } = [];
        public int Index;
        public bool Asked, Loading;
        public string? Problem;
    }

    private enum PickZone { Back, Kinds, Tiles }

    private Overlay? _pictures;
    private string _pickId = "";
    private PickList[] _picks = [];
    private int _pickKind; // 0 covers, 1 banners
    private PickZone _pickZone;
    private int _pickTicket;
    private int _pickColumns;
    private bool _picking; // one is being fetched

    private Grid? _pickRoot;
    private Border? _pickBack;
    private TextBlock? _pickTitle, _pickCount;
    private ProgressRing? _pickRing;
    private readonly List<Border> _pickChips = [];
    private ScrollViewer? _pickScroll;
    private Canvas? _pickGrid;

    // ---------- Opening and closing ----------

    private void OpenPictures(Game game)
    {
        if (_pickRoot is null) MakePictures();
        _pictures ??= new Overlay("Pictures", PicturesInput, ClosePictures);
        _pickId = game.Id;
        _picks = [new PickList(banner: false), new PickList(banner: true)];
        (_pickKind, _pickZone, _picking) = (0, PickZone.Tiles, false);
        _pickTicket++;
        _pickTitle!.Text = game.Name;
        OpenOverlay(_pictures);
        ShowPicks();
        _pickRoot!.Visibility = Visibility.Visible;
        FadePage(shown: false);
        LibraryShade.Opacity = 1; // the same plain room as the library
        FadeElement(_pickRoot, show: true);
        Slide(_pickScroll!, new Vector3(0, 40, 0), show: true);
        UiSound.Play(UiSound.Kind.Open);
    }

    private async void ClosePictures(bool instant)
    {
        var ticket = ++_pickTicket;
        // What was tried and left. The game's picture stays, of course.
        if (_pageGame is { } game)
            foreach (var list in _picks)
            {
                var now = GameLibrary.OwnPicture(game, list.Banner);
                foreach (var tile in list.Tiles)
                    if (tile.File is { } file && !file.Equals(now, StringComparison.OrdinalIgnoreCase)) GameLibrary.DeleteArt(file);
            }
        _picks = [];
        FadePage(shown: true);
        LibraryShade.Opacity = 0;
        if (!instant)
        {
            FadeElement(_pickRoot!, show: false);
            await Task.Delay(170);
            if (ticket != _pickTicket) return;
        }
        _pickRoot!.Visibility = Visibility.Collapsed;
        _pickGrid!.Children.Clear(); // and the pictures' memory with them
    }

    private void FadePage(bool shown)
    {
        _pageRoot!.OpacityTransition ??= new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
        _pageRoot.Opacity = shown ? 1 : 0;
        _pageRoot.IsHitTestVisible = shown;
    }

    // ---------- What is on it ----------

    private void MakePictures()
    {
        _pickRoot = new Grid { Visibility = Visibility.Collapsed };
        _pickBack = RoundBack(() => CloseOverlay(_pictures!));
        _pickBack.Margin = new Thickness(96, 46, 0, 0);
        _pickRoot.Children.Add(_pickBack);
        _pickTitle = PageWords("", 28, strong: true);
        (_pickTitle.VerticalAlignment, _pickTitle.HorizontalAlignment) = (VerticalAlignment.Center, HorizontalAlignment.Left);
        var title = new Grid { Height = 52, Margin = new Thickness(170, 46, 420, 0), VerticalAlignment = VerticalAlignment.Top };
        title.Children.Add(_pickTitle);
        _pickRoot.Children.Add(title);

        // Covers or banners, on the library's line of launchers
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (text, kind) in new[] { ("COVER", 0), ("BANNER", 1) })
        {
            var label = PageWords(text, 16, strong: true);
            label.CharacterSpacing = 100;
            var chip = new Border { Height = 44, Padding = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(22), Child = label };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, kind == 0 ? "Cover" : "Banner");
            Clickable(chip, () => { _pickZone = PickZone.Kinds; PickKind(kind); });
            kinds.Children.Add(chip);
            _pickChips.Add(chip);
        }
        _pickCount = PageWords("", 17, strong: true, opacity: 0.6);
        _pickCount.CharacterSpacing = 100;
        _pickRing = new ProgressRing { Width = 24, Height = 24, MinWidth = 24, MinHeight = 24, Foreground = White, IsActive = false };
        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        state.Children.Add(_pickRing);
        state.Children.Add(_pickCount);
        var line = new Grid { Height = 52, Margin = new Thickness(96, 128, 96, 0), VerticalAlignment = VerticalAlignment.Top };
        line.Children.Add(kinds);
        line.Children.Add(state);
        _pickRoot.Children.Add(line);

        _pickGrid = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _pickScroll = new ScrollViewer
        {
            Margin = new Thickness(0, 200, 0, 0), Padding = new Thickness(88, 0, 88, 40), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Enabled, IsTabStop = false, Content = _pickGrid,
        };
        _pickRoot.Children.Add(_pickScroll);
        PageLayer.Children.Add(_pickRoot);
    }

    /// <summary>The covers or the banners, whichever is picked at the top. What is on this PC at once, Steam's when they come.</summary>
    private void ShowPicks()
    {
        if (_pageGame is not { } game) return;
        var list = _picks[_pickKind];
        if (list.Tiles.Count == 0)
        {
            list.Tiles.Add(new PickTile(null, null, automatic: true));
            if (GameLibrary.OwnPicture(game, list.Banner) is { } own) list.Tiles.Add(new PickTile(null, own));
            list.Index = list.Tiles.Count - 1; // the one it has now
        }
        _pickGrid!.Children.Clear();
        for (var i = 0; i < list.Tiles.Count; i++) AddPickTile(game, list, i);
        SizePicks(list);
        RefreshPicks();
        _pickScroll!.ChangeView(null, 0, null, disableAnimation: true);
        if (!list.Asked) LoadChoices(game, list);
    }

    private async void LoadChoices(Game game, PickList list)
    {
        var ticket = _pickTicket;
        (list.Asked, list.Loading, list.Problem) = (true, true, null);
        RefreshPicks();
        List<ArtLibrary.Choice> found = [];
        try { found = await Task.Run(() => ArtLibrary.ChoicesAsync(game, list.Banner)) ?? []; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            App.Note($"pictures: Steam's list for {game.Id} did not come: {e.Message}");
            (list.Problem, list.Asked) = ("COULD NOT REACH STEAM", false); // asked again next time
        }
        if (ticket != _pickTicket) return;
        list.Loading = false;
        var showing = _picks[_pickKind] == list;
        foreach (var choice in found)
        {
            list.Tiles.Add(new PickTile(choice, null));
            if (showing) FadeElement(AddPickTile(game, list, list.Tiles.Count - 1), show: true);
        }
        if (!showing) return;
        SizePicks(list);
        RefreshPicks();
    }

    // As wide as the library's covers, or two of them for a banner; 8 around each is the ring's.
    private double PickWide => Math.Floor((Design.Width - 176) / _pickColumns);
    private static double PickHigh(PickList list, double wide) => Math.Round((wide - 16) * (list.Banner ? 9 / 16.0 : 1.5)) + 16;

    private Border AddPickTile(Game game, PickList list, int index)
    {
        _pickColumns = list.Banner ? Math.Max(2, (int)Math.Round((Design.Width - 176) / 432)) : Math.Max(3, (int)Math.Round((Design.Width - 176) / 216));
        var tile = list.Tiles[index];
        double wide = PickWide, high = PickHigh(list, wide);
        var inside = new Grid { CornerRadius = new CornerRadius(12), Background = Glass };

        var from = tile.Automatic ? ArtLibrary.Automatic(game, list.Banner) : tile.File ?? tile.Choice?.Small;
        // Without a cover a game's tile is the middle of its banner with its logo on it (Game.Cover), so that is Default then.
        var crop = tile.Automatic && !list.Banner && from is null;
        if (crop) from = game.HeroPath;
        if (from is not null && Uri.TryCreate(from, UriKind.Absolute, out var uri))
        {
            // Decoded at the size it is shown at: by height for a cover, since a screenshot is cut to its middle.
            var picture = new BitmapImage();
            var height = (int)Math.Ceiling(high * Math.Max(1, ActualHeight * (XamlRoot?.RasterizationScale ?? 1) / 1080));
            picture.DecodePixelHeight = height;
            picture.UriSource = uri;
            inside.Children.Add(new Image { Source = picture, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        if (crop && from is not null)
        {
            inside.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)) });
            if (game.LogoPath is not null)
                inside.Children.Add(new Image { Source = game.Logo, Stretch = Stretch.Uniform, MaxWidth = 150, MaxHeight = 104, Margin = new Thickness(14, 0, 14, 28) });
        }
        inside.Children.Add(new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)) });
        if (tile.Automatic)
            inside.Children.Add(new Border
            {
                Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(10), CornerRadius = new CornerRadius(17), Child = PageWords("Default", 16, strong: true),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0x10, 0x12, 0x16)),
            });
        tile.Mark = CornerMark("\uE73E", 36, 10);
        inside.Children.Add(tile.Mark);

        tile.Ring = new Border { Width = wide, Height = high, Padding = new Thickness(5), CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(3), BorderBrush = Clear, Child = inside };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile.Ring, tile.Automatic ? "Default" : $"Picture {index}");
        Clickable(tile.Ring, () =>
        {
            _pickZone = PickZone.Tiles;
            list.Index = index;
            RefreshPicks();
            TakePicture();
        });
        Canvas.SetLeft(tile.Ring, index % _pickColumns * wide);
        Canvas.SetTop(tile.Ring, index / _pickColumns * high);
        _pickGrid!.Children.Add(tile.Ring);
        return tile.Ring;
    }

    private void SizePicks(PickList list)
    {
        _pickGrid!.Width = Design.Width - 176;
        _pickGrid.Height = (list.Tiles.Count + _pickColumns - 1) / _pickColumns * PickHigh(list, PickWide);
    }

    private void RefreshPicks()
    {
        if (_pageGame is not { } game || _picks.Length == 0) return;
        var list = _picks[_pickKind];
        _pickBack!.Background = _pickZone == PickZone.Back ? White : Glass;
        if (_pickBack.Child is FontIcon back) back.Foreground = _pickZone == PickZone.Back ? Ink : White;
        for (var i = 0; i < _pickChips.Count; i++)
        {
            var (focused, current) = (_pickZone == PickZone.Kinds && i == _pickKind, i == _pickKind);
            _pickChips[i].Background = focused ? White : current ? Glass : Clear;
            if (_pickChips[i].Child is TextBlock t) (t.Foreground, t.Opacity) = (focused ? Ink : White, focused || current ? 1 : 0.6);
        }
        var own = GameLibrary.OwnPicture(game, list.Banner);
        for (var i = 0; i < list.Tiles.Count; i++)
        {
            var tile = list.Tiles[i];
            tile.Ring!.BorderBrush = _pickZone == PickZone.Tiles && i == list.Index ? White : Clear;
            var has = own is null ? tile.Automatic : own.Equals(tile.File, StringComparison.OrdinalIgnoreCase);
            tile.Mark!.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }
        _pickRing!.IsActive = list.Loading;
        _pickRing.Visibility = list.Loading ? Visibility.Visible : Visibility.Collapsed;
        _pickCount!.Text = list.Problem
            ?? (list.Loading ? "" : list.Tiles.Exists(t => t.Choice is not null)
                ? Game.Plural(list.Tiles.Count, "picture").ToUpper(System.Globalization.CultureInfo.CurrentCulture) : "NO OTHER PICTURES FOUND");
    }

    // ---------- Picking ----------

    /// <summary>A on a picture: the game has it from now on. Steam's are fetched first, which takes a moment.</summary>
    private async void TakePicture()
    {
        if (_picking || _pageGame is not { } game || _picks.Length == 0) return;
        var list = _picks[_pickKind];
        var tile = list.Tiles[list.Index];
        var ticket = _pickTicket;
        if (tile.Mark!.Visibility == Visibility.Visible) { UiSound.Play(UiSound.Kind.Bump); return; } // it has this one
        Pulse(tile.Ring!);
        UiSound.Play(UiSound.Kind.Accept);
        if (tile is { Choice: { } choice, File: null })
        {
            _picking = true;
            var busy = new ProgressRing { Width = 44, Height = 44, Foreground = White, IsActive = true };
            if (tile.Ring!.Child is Grid inside) inside.Children.Add(busy);
            string? file = null;
            try { file = await Task.Run(() => ArtLibrary.TakeAsync(game.Id, choice, list.Banner)); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                App.Note($"pictures: could not fetch one for {game.Id}: {e.Message}");
            }
            _picking = false;
            busy.IsActive = false;
            (busy.Parent as Grid)?.Children.Remove(busy);
            if (ticket != _pickTicket) { GameLibrary.DeleteArt(file); return; } // gone from the page meanwhile
            list.Problem = file is null ? "COULD NOT GET THIS PICTURE" : null;
            if (file is null) { RefreshPicks(); UiSound.Play(UiSound.Kind.Bump); return; }
            tile.File = file;
        }
        else list.Problem = null;
        _host.SetPicture(game, list.Banner, tile.File);
        if (list.Banner && _pageGame is { } now)
        {
            // Your own banner leads the pictures behind the page, so they start again.
            _sceneGameId = null;
            ShowArt(now, immediate: true);
            if (_scenes.Count > 0) ShowScene(0, slow: false);
        }
        RefreshPicks();
    }

    private void PickKind(int kind)
    {
        if (kind == _pickKind) { RefreshPicks(); return; }
        _pickKind = kind;
        ShowPicks();
        FadeElement(_pickGrid!, show: true);
    }

    private void PicturesInput(Pad pad)
    {
        if (_picks.Length == 0) return;
        var list = _picks[_pickKind];
        var (zone, col) = (_pickZone, list.Index % _pickColumns);
        switch (pad)
        {
            case Pad.B: UiSound.Play(UiSound.Kind.Back); CloseOverlay(_pictures!); return;
            case Pad.LB or Pad.RB:
                if (pad == Pad.LB == (_pickKind == 0)) { UiSound.Play(UiSound.Kind.Bump); return; }
                PickKind(1 - _pickKind);
                break;
            case Pad.A when zone == PickZone.Tiles: TakePicture(); return;
            case Pad.A when zone == PickZone.Back: UiSound.Play(UiSound.Kind.Back); CloseOverlay(_pictures!); return;
            case Pad.A when zone == PickZone.Kinds: _pickZone = PickZone.Tiles; break;
            case Pad.Down when zone == PickZone.Back: _pickZone = PickZone.Kinds; break;
            case Pad.Down when zone == PickZone.Kinds: _pickZone = PickZone.Tiles; break;
            case Pad.Up when zone == PickZone.Kinds: _pickZone = PickZone.Back; break;
            case Pad.Left when zone == PickZone.Kinds && _pickKind == 1: PickKind(0); break;
            case Pad.Right when zone == PickZone.Kinds && _pickKind == 0: PickKind(1); break;
            case Pad.Up when zone == PickZone.Tiles && list.Index < _pickColumns: _pickZone = PickZone.Kinds; break;
            case Pad.Up when zone == PickZone.Tiles: list.Index -= _pickColumns; break;
            case Pad.Down when zone == PickZone.Tiles && (list.Index / _pickColumns + 1) * _pickColumns < list.Tiles.Count:
                list.Index = Math.Min(list.Index + _pickColumns, list.Tiles.Count - 1);
                break;
            case Pad.Left when zone == PickZone.Tiles && col > 0: list.Index--; break;
            case Pad.Right when zone == PickZone.Tiles && col < _pickColumns - 1 && list.Index < list.Tiles.Count - 1: list.Index++; break;
            case Pad.Up or Pad.Down or Pad.Left or Pad.Right: UiSound.Play(UiSound.Kind.Bump); return;
            default: return;
        }
        RefreshPicks();
        BringPickIntoView();
        UiSound.Play(UiSound.Kind.Move);
    }

    private void BringPickIntoView()
    {
        var list = _picks[_pickKind];
        if (_pickScroll!.ScrollableHeight <= 0) return;
        var high = PickHigh(list, PickWide);
        var top = list.Index / _pickColumns * high;
        var (from, room) = (_pickScroll.VerticalOffset, _pickScroll.ViewportHeight);
        if (top < from) _pickScroll.ChangeView(null, top, null);
        else if (top + high + 24 > from + room) _pickScroll.ChangeView(null, top + high + 24 - room, null);
    }
}
