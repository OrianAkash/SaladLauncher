using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Control;
using PlayState = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace GameLauncher.Services;

/// <summary>
/// The music other apps play: Spotify, a browser, any app that shows up in Windows' own media controls (the ones in the
/// volume flyout and on the keyboard). Windows passes on what they say and the presses on play, pause, next and previous,
/// so there is no account, no login and nothing on the network.
/// Windows tells when something changes, so nothing runs in between. How much is followed is up to
/// <see cref="Watch"/>: nothing, only whether something plays (console mode's own music makes room for it), or all of it
/// with the title and the picture (the quick menu is open). Everything here happens off the window's thread.
/// </summary>
internal static class NowPlaying
{
    /// <summary>What an app plays.</summary>
    /// <param name="Picture">An image file, as the app gave it.</param>
    /// <param name="Framed">The picture is Spotify's kind: the cover, with an empty frame around it and the logo under it.</param>
    public sealed record Track(string App, string Title, string Artist, bool Playing, bool CanPlay, bool CanPrevious, bool CanNext,
        byte[]? Picture, bool Framed);

    public enum Look { Nothing, Playing, Everything }

    public enum Press { PlayOrPause, Previous, Next }

    /// <summary>The app to show and control, with its title once <see cref="Look.Everything"/> is followed; null when no
    /// app has anything.</summary>
    public static Track? Now { get; private set; }

    /// <summary>Another app plays something. Null until that is known.</summary>
    public static bool? Playing { get; private set; }

    /// <summary><see cref="Now"/> or <see cref="Playing"/> changed (on a thread of its own).</summary>
    public static event Action? Changed;

    /// <summary>
    /// Tests: only apps with this in their name are looked at, and pressed. A test launcher (its power switch is on dry run)
    /// without it sees no app at all, so a test can never touch the user's own music.
    /// </summary>
    private static readonly string? Only = Environment.GetEnvironmentVariable("GAMELAUNCHER_MEDIA_ONLY") is { Length: > 0 } only ? only
        : Environment.GetEnvironmentVariable("GAMELAUNCHER_POWER_DRYRUN") == "1" ? "\0" : null;

    private static readonly Lock Gate = new();
    private static Task _turn = Task.CompletedTask;
    private static int _asked;
    private static volatile Look _look;

    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static List<GlobalSystemMediaTransportControlsSession> _sessions = [];
    private static bool _listening, _listOld = true, _titlesOld = true;
    private static GlobalSystemMediaTransportControlsSession? _shown;
    private static string? _held; // the app that was pressed, while the menu is open: it stays the one on show

    /// <summary>One thing after the other, each on the thread pool.</summary>
    private static Task<T> InTurn<T>(Func<Task<T>> work)
    {
        lock (Gate)
        {
            var next = _turn.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _turn = next;
            return next;
        }
    }

    /// <summary>How much to follow from now on.</summary>
    public static void Watch(Look look)
    {
        if (_look == look) return;
        if (look == Look.Everything) _titlesOld = true;
        if (look != Look.Everything) _held = null;
        _look = look;
        LookSoon();
    }

    private static void LookSoon()
    {
        if (Interlocked.Exchange(ref _asked, 1) == 1) return; // one that hasn't begun yet will see this too
        _ = InTurn(async () =>
        {
            Interlocked.Exchange(ref _asked, 0);
            try { await LookAsync().ConfigureAwait(false); }
            catch (Exception e)
            {
                // Windows' media service restarted, or isn't there (Windows N without the Media Feature Pack).
                App.Note($"music apps: no answer ({e.GetType().Name} {e.HResult:x8})");
                Forget();
                Tell(null, false);
            }
            return true;
        });
    }

    private static async Task LookAsync()
    {
        var look = _look;
        if (look == Look.Nothing)
        {
            Forget();
            (Now, Playing) = (null, null); // not told: nobody is looking
            return;
        }
        if (Only == "\0") { Tell(null, false); return; }

        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if (!_listening)
        {
            _manager.SessionsChanged += OnSessionsChanged;
            _listening = true;
            _listOld = true;
        }
        if (_listOld)
        {
            _listOld = false;
            foreach (var session in _sessions) Unhook(session);
            _sessions = [];
            foreach (var session in _manager.GetSessions())
            {
                if (IsOwn(session.SourceAppUserModelId) || (Only is not null && !session.SourceAppUserModelId.Contains(Only, StringComparison.OrdinalIgnoreCase))) continue;
                session.PlaybackInfoChanged += OnPlaybackChanged;
                session.MediaPropertiesChanged += OnTitleChanged;
                _sessions.Add(session);
            }
            _titlesOld = true;
        }

        // The one to show: the app that was just pressed, else one that plays, else Spotify, else the first.
        GlobalSystemMediaTransportControlsSession? best = null;
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? how = null;
        var (rank, any, bestPlays) = (-1, false, false);
        foreach (var session in _sessions)
        {
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? info;
            try { info = session.GetPlaybackInfo(); }
            catch (COMException) { continue; } // just closed
            // Between two songs some apps say "changing" for a moment: as before.
            var plays = info?.PlaybackStatus is PlayState.Playing
                || (info?.PlaybackStatus is PlayState.Changing && Now is { Playing: true } was && was.App == session.SourceAppUserModelId);
            if (info is null || (!plays && info.PlaybackStatus is not (PlayState.Paused or PlayState.Changing)) || info.PlaybackType is MediaPlaybackType.Image) continue;
            any |= plays;
            var app = session.SourceAppUserModelId;
            var its = (app == _held ? 4 : 0) + (plays ? 2 : 0) + (IsSpotify(app) ? 1 : 0);
            if (its <= rank) continue;
            (rank, best, how, bestPlays) = (its, session, info, plays);
        }

        if (best is null || how is null)
        {
            _shown = null;
            Tell(null, any);
            return;
        }
        var controls = how.Controls;
        var before = Now;
        var same = before?.App == best.SourceAppUserModelId;
        var track = new Track(best.SourceAppUserModelId, same ? before!.Title : "", same ? before!.Artist : "", bestPlays,
            controls.IsPlayPauseToggleEnabled || (bestPlays ? controls.IsPauseEnabled : controls.IsPlayEnabled),
            controls.IsPreviousEnabled, controls.IsNextEnabled, same ? before!.Picture : null, same && before!.Framed);
        _shown = best;
        if (look != Look.Everything || (same && !_titlesOld)) { Tell(track, any); return; }

        _titlesOld = false;
        try
        {
            var says = await best.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            var title = OneLine(says?.Title);
            track = track with
            {
                Title = title.Length > 0 ? title : AppName(track.App),
                Artist = title.Length > 0 ? OneLine(says?.Artist is { Length: > 0 } artist ? artist : says?.AlbumArtist) : "",
            };
            Tell(track, any); // the picture can take a moment longer
            var picture = await PictureAsync(says?.Thumbnail).ConfigureAwait(false);
            track = track with { Picture = picture, Framed = picture is not null && IsSpotify(track.App) && await IsFramedAsync(picture).ConfigureAwait(false) };
        }
        catch (Exception e) when (e is COMException or TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (track.Title.Length == 0) track = track with { Title = AppName(track.App) };
        }
        Tell(track, any);
    }

    /// <summary>A press for the app on show. False when it didn't take it.</summary>
    public static Task<bool> Send(Press press) => InTurn(async () =>
    {
        if (_shown is not { } session || Now is not { } track) return false;
        _held = track.App;
        try
        {
            var took = press switch
            {
                Press.Previous => session.TrySkipPreviousAsync(),
                Press.Next => session.TrySkipNextAsync(),
                _ when session.GetPlaybackInfo().Controls.IsPlayPauseToggleEnabled => session.TryTogglePlayPauseAsync(),
                _ => track.Playing ? session.TryPauseAsync() : session.TryPlayAsync(),
            };
            return await took.AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is COMException or TimeoutException) { return false; }
    });

    private static void Tell(Track? track, bool playing)
    {
        if (_look == Look.Nothing) return; // turned off meanwhile
        if (Playing != playing) App.Note($"music apps: {(playing ? $"{AppName(track?.App ?? "one")} plays" : "quiet")}");
        if (track == Now && playing == Playing) return;
        (Now, Playing) = (track, playing);
        Changed?.Invoke();
    }

    private static void Forget()
    {
        foreach (var session in _sessions) Unhook(session);
        _sessions = [];
        _shown = null;
        if (_listening && _manager is not null)
        {
            try { _manager.SessionsChanged -= OnSessionsChanged; } catch (COMException) { }
        }
        _listening = false;
        _manager = null; // asked for again: Windows' media service may be another one by then
    }

    private static void Unhook(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            session.PlaybackInfoChanged -= OnPlaybackChanged;
            session.MediaPropertiesChanged -= OnTitleChanged;
        }
        catch (COMException) { } // gone already
    }

    private static void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs e)
    {
        _listOld = true;
        LookSoon();
    }

    private static void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs e) => LookSoon();

    private static void OnTitleChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs e)
    {
        _titlesOld = true;
        if (_look == Look.Everything) LookSoon();
    }

    // ---------- Details ----------

    private const uint LargestPicture = 8_000_000;

    private static async Task<byte[]?> PictureAsync(Windows.Storage.Streams.IRandomAccessStreamReference? picture)
    {
        if (picture is null) return null;
        using var stream = await picture.OpenReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        if (stream.Size is 0 or > LargestPicture) return null;
        using var reader = new Windows.Storage.Streams.DataReader(stream);
        var size = await reader.LoadAsync((uint)stream.Size).AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        // The same picture again (some apps tell it twice): the same bytes, so nothing is drawn anew.
        return Now?.Picture is { } old && old.AsSpan().SequenceEqual(bytes) ? old : bytes;
    }

    /// <summary>The kind of picture Spotify hands to Windows: 300 by 300, the cover 234 wide at the top in the middle.</summary>
    public const int FramedSide = 300, CoverSide = 234, CoverLeft = 33;

    /// <summary>That kind for sure: its size, and nothing at all left and right of the cover.</summary>
    private static async Task<bool> IsFramedAsync(byte[] picture)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(picture.AsBuffer()).AsTask().ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
        if (decoder.PixelWidth != FramedSide || decoder.PixelHeight != FramedSide) return false;
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false)).DetachPixelData();
        for (var y = 0; y < FramedSide; y += 6)
            foreach (var x in (int[])[4, CoverLeft / 2, FramedSide - CoverLeft / 2, FramedSide - 5])
                if (pixels[(y * FramedSide + x) * 4 + 3] != 0) return false;
        return true;
    }

    public static bool IsSpotify(string app) => app.Contains("Spotify", StringComparison.OrdinalIgnoreCase);

    private static bool IsOwn(string app) =>
        app.Contains("SaladLauncher", StringComparison.OrdinalIgnoreCase) || app.Equals(Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);

    /// <summary>An app that gives no title: its own name. Windows knows it by its program ("vlc.exe") or an id
    /// ("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic").</summary>
    private static string AppName(string app)
    {
        var name = app.Split('!')[0].Split('_')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
        else if (name.LastIndexOf('.') is > 0 and var dot && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length == 0 ? "Music" : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>One line, whatever the app put in it.</summary>
    private static string OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 200 ? text : text[..200];
    }
}
