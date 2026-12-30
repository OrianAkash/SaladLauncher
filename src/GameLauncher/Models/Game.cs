using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace GameLauncher.Models;

/// <summary>One installed game. Partial so CsWinRT can generate AOT-safe interop for it.</summary>
public sealed partial class Game : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private bool _isSelected;
    private static readonly System.ComponentModel.PropertyChangedEventArgs IsSelectedChanged = new(nameof(IsSelected));

    /// <summary>The tile the user picked (or the first search match). Only it has a Play button.</summary>
    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, IsSelectedChanged);
        }
    }

    private bool _isRunning, _favorite;
    private static readonly System.ComponentModel.PropertyChangedEventArgs IsRunningChanged = new(nameof(IsRunning)), FavoriteChanged = new(nameof(Favorite));

    /// <summary>It is being played right now (MainWindow.Running.cs): its cover has a small play mark.</summary>
    [JsonIgnore]
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value) return;
            _isRunning = value;
            PropertyChanged?.Invoke(this, IsRunningChanged);
        }
    }

    // Text made from the name or launcher, read again every time a tile shows the game: made once, and again
    // only when the name or launcher changes (an edit, a rescan).
    private string? _playLabel, _playLabelOf, _sourceLabel, _sourceLabelOf, _coverTitle, _coverTitleOf;

    [JsonIgnore]
    public string PlayLabel
    {
        get
        {
            if (!ReferenceEquals(_playLabelOf, Name)) (_playLabelOf, _playLabel) = (Name, $"Play {Name}");
            return _playLabel!;
        }
    }

    /// <summary>What a launcher is called on a filter: games you added yourself come from no launcher.</summary>
    public static string NameOf(string source) => source == AddedSource ? "Other" : source;

    /// <summary>The launcher as a Label (capitals), under covers and on the banner. Empty for a game you added yourself:
    /// "ADDED" would read like a store.</summary>
    [JsonIgnore]
    public string SourceLabel
    {
        get
        {
            if (!ReferenceEquals(_sourceLabelOf, Source))
                (_sourceLabelOf, _sourceLabel) = (Source, IsAdded ? "" : Source.ToUpper(System.Globalization.CultureInfo.CurrentCulture));
            return _sourceLabel!;
        }
    }

    /// <summary>Stable key, e.g. "steam:440". Used to keep play history across rescans.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Steam, Epic, GOG, Xbox, Ubisoft, Battle.net, EA, or Added for games the user added by hand.</summary>
    public string Source { get; set; } = "";
    /// <summary>A URI (steam://...) or an exe path, started with ShellExecute.</summary>
    public string LaunchTarget { get; set; } = "";
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? InstallDir { get; set; }
    /// <summary>Portrait cover (2:3), shown on the grid tile.</summary>
    public string? CoverPath { get; set; }
    /// <summary>Wide key art, shown behind the "Jump back in" banner.</summary>
    public string? HeroPath { get; set; }
    /// <summary>Transparent title logo, drawn on top of the hero art.</summary>
    public string? LogoPath { get; set; }
    public DateTime? LastPlayed { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Right after the game played last, here and in console mode's home row, with a star on its cover.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite == value) return;
            _favorite = value;
            PropertyChanged?.Invoke(this, FavoriteChanged);
        }
    }
    /// <summary>When it joined a library that was there already. Null for the games of the very first scan.</summary>
    public DateTime? Arrived { get; set; }

    /// <summary>Installed lately and not played since: console mode shows it near the front of its row, marked NEW.</summary>
    [JsonIgnore]
    public bool IsNew => Arrived is { } since && DateTime.Now - since < TimeSpan.FromDays(14) && !(LastPlayed > since);

    /// <summary>Source shown for games the user added themselves (like Steam's "non-Steam game").</summary>
    public const string AddedSource = "Added";
    public const string AddedIdPrefix = "added:";

    /// <summary>Added by hand: no scanner finds it, so rescans keep it, and it can be edited and removed.</summary>
    [JsonIgnore] public bool IsAdded => Id.StartsWith(AddedIdPrefix, StringComparison.Ordinal);

    // ---------- Your own name and pictures for a game a scanner finds (Edit) ----------
    // Every rescan reports the launcher's own name and pictures again; these win over them and are kept.
    // Games added by hand don't need them: their Name and pictures are yours already.

    /// <summary>The name you gave it, or null for the launcher's own.</summary>
    public string? UserName { get; set; }
    /// <summary>Your cover and banner (copies in the launcher's art folder), or null for the launcher's own.</summary>
    public string? UserCover { get; set; }
    public string? UserBanner { get; set; }
    /// <summary>What the launcher itself reported, so Reset can go straight back to it.</summary>
    public string? ScannedName { get; set; }
    public string? ScannedCover { get; set; }
    public string? ScannedHero { get; set; }

    // ---------- This game's own settings (Game settings, GameDialog) ----------
    // Null means the same as other games, and is left out of games.json.

    /// <summary>Turbo always (true) or never (false) for this game, whatever the switch or console mode says.</summary>
    public bool? UseTurbo { get; set; }
    /// <summary>The FPS counter always (true) or never (false) for this game, whatever its page says.</summary>
    public bool? ShowFps { get; set; }
    /// <summary>Your launch options for a game a launcher found, on top of what that launcher starts it with
    /// (<see cref="Arguments"/>). A game added by hand has them in Arguments already.</summary>
    public string? UserArguments { get; set; }

    /// <summary>Fresh from a scanner: keep what it reported, before any edits go on top.</summary>
    public void RememberScanned() => (ScannedName, ScannedCover, ScannedHero) = (Name, CoverPath, HeroPath);

    /// <summary>Puts your edits and this game's own settings (kept on the previous copy of this game) back on a fresh
    /// scan of it.</summary>
    public void TakeEdits(Game previous)
    {
        if (IsAdded) return; // no scan makes a new copy of it: everything on it is yours already
        (Favorite, Arrived) = (previous.Favorite, previous.Arrived);
        (UseTurbo, ShowFps, UserArguments) = (previous.UseTurbo, previous.ShowFps, previous.UserArguments);
        (UserName, UserCover, UserBanner) = (previous.UserName, previous.UserCover, previous.UserBanner);
        Name = UserName ?? ScannedName ?? Name;
        // This is a fresh scan (RememberScanned), so the launcher's own pictures are the Scanned ones.
        CoverPath = UserCover is not null && File.Exists(UserCover) ? UserCover : ScannedCover;
        HeroPath = UserBanner is not null && File.Exists(UserBanner) ? UserBanner : ScannedHero;
    }

    /// <summary>Drops decoded art after the art paths change, so the next bind loads the new images.</summary>
    public void ResetArt() => _cover = _hero = _logo = _thumb = null;

    /// <summary>New art arrived in the background: tiles on screen swap it in place, no grid rebuild.</summary>
    public void ArtChanged()
    {
        ResetArt();
        if (PropertyChanged is not { } changed) return; // not on screen
        foreach (var args in ArtProperties) changed(this, args);
    }

    /// <summary>Its logo is drawn differently from now on (Services/LogoLook.cs).</summary>
    public void LogoChanged()
    {
        _logo = null;
        PropertyChanged?.Invoke(this, ArtProperties[1]);
    }

    private static readonly System.ComponentModel.PropertyChangedEventArgs[] ArtProperties =
        [new(nameof(Cover)), new(nameof(TileLogo)), new(nameof(TileBrush)), new(nameof(ShowsNameOnTile)), new(nameof(TileDimVisibility)),
         new(nameof(Thumb))];

    // ---------- Images (created lazily on the UI thread, decoded off it) ----------

    private BitmapImage? _cover, _hero, _logo, _thumb;

    /// <summary>
    /// Tile art. A portrait cover is decoded at 2x tile width, so big Steam art doesn't cost memory or
    /// frame time. With only wide hero art, the tile shows a crop of it, decoded wider to stay sharp.
    /// </summary>
    [JsonIgnore]
    public ImageSource? Cover => _cover ??= CoverPath is not null ? Load(CoverPath, 320) : Load(HeroPath, 1200);
    [JsonIgnore] public ImageSource? Hero => _hero ??= Load(HeroPath, 1920);
    [JsonIgnore] public ImageSource? Logo => _logo ??= Load(Services.LogoLook.For(LogoPath), 800);
    /// <summary>The cover at the size of a row in quick launch (or the middle of the wide art), so opening that never
    /// has to read a full size cover.</summary>
    [JsonIgnore]
    public ImageSource? Thumb => _thumb ??= Uri.TryCreate(CoverPath ?? HeroPath, UriKind.Absolute, out var uri)
        ? new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelHeight = 48, UriSource = uri }
        : null;

    private static BitmapImage? Load(string? path, int decodeWidth) =>
        path is not null && Uri.TryCreate(path, UriKind.Absolute, out var uri)
            ? new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = uri }
            : null;

    // ---------- Tiles without a portrait cover ----------
    // Three looks: a real cover; a crop of the wide art with the logo (or name) on top;
    // or, with no art at all, a colored tile with the name.

    private bool HeroTile => CoverPath is null && HeroPath is not null;

    /// <summary>The name is printed on the tile when nothing else on it says which game it is.</summary>
    [JsonIgnore]
    public bool ShowsNameOnTile => CoverPath is null && (HeroPath is null || LogoPath is null);

    /// <summary>The name as it is printed in place of box art or a logo: in capitals, like a title card.</summary>
    [JsonIgnore]
    public string CoverTitle
    {
        get
        {
            if (!ReferenceEquals(_coverTitleOf, Name))
                (_coverTitleOf, _coverTitle) = (Name, Name.ToUpper(System.Globalization.CultureInfo.CurrentCulture));
            return _coverTitle!;
        }
    }

    /// <summary>Dims a hero crop so the logo or name on it reads.</summary>
    [JsonIgnore] public Visibility TileDimVisibility => HeroTile ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore] public ImageSource? TileLogo => HeroTile ? Logo : null;

    /// <summary>A muted, stable color per game, so art-less tiles are told apart at a glance.</summary>
    [JsonIgnore]
    public Brush TileBrush => CoverPath is null && HeroPath is null ? TilePalette.For(Id) : TilePalette.Loading;

    // ---------- Text ----------

    /// <summary>"Played 3 hours ago", switching to an absolute date after a week.</summary>
    [JsonIgnore]
    public string LastPlayedText
    {
        get
        {
            if (LastPlayed is not { } t) return "";
            var ago = DateTime.Now - t;
            if (ago < TimeSpan.FromMinutes(1)) return "Played just now";
            if (ago < TimeSpan.FromHours(1)) return $"Played {Plural((int)ago.TotalMinutes, "minute")} ago";
            if (ago < TimeSpan.FromDays(1)) return $"Played {Plural((int)ago.TotalHours, "hour")} ago";
            var days = (DateTime.Today - t.Date).Days; // calendar days, so 23:00 yesterday is "yesterday"
            if (days == 1) return "Played yesterday";
            if (days < 7) return $"Played {days} days ago";
            // Full month names: short ones carry a period in some languages ("Dec." in English (Canada)).
            return t.Year == DateTime.Now.Year ? $"Played {t:d MMMM}" : $"Played {t:d MMMM yyyy}";
        }
    }

    /// <summary>"Played 2 days ago, 128 hours in total": the second part once it is known.</summary>
    public static string PlayedLine(string when, string? hours) =>
        hours is null ? when : when.Length == 0 ? $"{hours} in total" : $"{when}, {hours} in total";

    /// <summary>"1 game", "20 games". Pass the plural for irregular words ("match", "matches").</summary>
    public static string Plural(int n, string one, string? many = null) =>
        n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    /// <summary>What Narrator reads for a grid tile (GridView falls back to ToString()).</summary>
    public override string ToString() => Name;
}

/// <summary>Shared brushes for tiles. Created on first use, which is always the UI thread (x:Bind).</summary>
internal static class TilePalette
{
    // Deep, low-chroma pairs (top-left, bottom-right) that sit quietly next to real cover art.
    private static readonly (uint A, uint B)[] Pairs =
    [
        (0xFF34406A, 0xFF1A2038), // indigo
        (0xFF22585C, 0xFF112C2E), // teal
        (0xFF553260, 0xFF2A1830), // plum
        (0xFF6A3C24, 0xFF351E12), // rust
        (0xFF46532A, 0xFF232A15), // olive
        (0xFF424852, 0xFF202328), // slate
        (0xFF66283A, 0xFF33141D), // wine
        (0xFF285238, 0xFF14291C), // forest
    ];

    private static Brush[]? _brushes;
    private static Brush? _loading;

    public static Brush Loading => _loading ??= new SolidColorBrush(Color.FromArgb(0xFF, 0x2A, 0x2A, 0x2A));

    public static Brush For(string id)
    {
        _brushes ??= Pairs.Select(p => (Brush)new LinearGradientBrush
        {
            StartPoint = new(0, 0),
            EndPoint = new(1, 1),
            GradientStops = { new GradientStop { Color = C(p.A), Offset = 0 }, new GradientStop { Color = C(p.B), Offset = 1 } },
        }).ToArray();

        return _brushes[Index(id)];
    }

    /// <summary>A name-only tile's colors, for the window's color wash (MainWindow.Ambient.cs).</summary>
    public static uint[] Colors(string id)
    {
        var (a, b) = Pairs[Index(id)];
        return [a, b, a];
    }

    private static int Index(string id)
    {
        // FNV-1a: string.GetHashCode is randomized per process, this stays the same between runs.
        uint h = 2166136261;
        foreach (var ch in id) h = (h ^ ch) * 16777619;
        return (int)(h % (uint)Pairs.Length);
    }

    private static Color C(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<Game>))]
internal sealed partial class GameJsonContext : JsonSerializerContext;

/// <summary>
/// Read-only list handed to the GridView. It implements the non-generic IList itself (rather than
/// inheriting it) so CsWinRT generates its WinRT interop at compile time, which Native AOT requires.
/// Filtering builds a new instance, so no change notifications are needed.
/// </summary>
public sealed partial class GameCollection(List<Game> items) : System.Collections.IList
{
    /// <summary>Where each game is, made on the first lookup (the grid asks when a game is picked, focused or
    /// scrolled to), so a lookup doesn't walk the list. The list never changes after it is handed over.</summary>
    private Dictionary<Game, int>? _index;

    private int Find(Game game)
    {
        if (_index is null)
        {
            _index = new Dictionary<Game, int>(items.Count, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < items.Count; i++) _index.TryAdd(items[i], i);
        }
        return _index.TryGetValue(game, out var at) ? at : -1;
    }

    public object? this[int index] { get => items[index]; set => throw new NotSupportedException(); }
    public int Count => items.Count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => items;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is Game g && Find(g) >= 0;
    public int IndexOf(object? value) => value is Game g ? Find(g) : -1;
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) => ((System.Collections.ICollection)items).CopyTo(array, index);
    public System.Collections.IEnumerator GetEnumerator() => items.GetEnumerator();
}
