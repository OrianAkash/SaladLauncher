using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameLauncher.Models;

namespace GameLauncher.Services;

/// <summary>
/// The in game FPS counter, like Steam's, without touching the game: it counts the frames the game presents
/// (FrameCounter, from Windows' own graphics events) and shows them in a small window over the game
/// (FrameOverlay). Works in windowed and borderless games; exclusive fullscreen hides every other window, this
/// one too.
///
/// A game started from the launcher is followed by its install folder, like Turbo follows it (GameWatch: a game
/// that hands over to a store's launcher while it starts isn't taken as closed). The counter shows only while a
/// program from that folder is in front and presenting frames, in the chosen corner of its window, and stops
/// once the game has closed. All of it runs on one background thread of its own, started at the first game and
/// ended with the last, so the launcher's start and its window never wait on it.
///
/// Windows lets a program read graphics events only with admin rights or as a member of Performance Log Users
/// (the group the Xbox Game Bar's FPS counter asks for too). The settings page asks Windows once to add the
/// user (<see cref="RequestAccessAsync"/>); the change takes effect at the next sign in.
/// </summary>
public static unsafe partial class FrameRate
{
    private static readonly string SettingsFile = Path.Combine(App.DataDir, "framerate.json");

    /// <summary>Windows' text size (1 at 100%), set by the window: the counter in games grows with it.</summary>
    public static double TextScale { get; set; } = 1;

    // ---------- Settings ----------

    private static FrameRateSettings? _settings;

    public static FrameRateSettings Settings
    {
        get
        {
            if (_settings is not null) return _settings;
            try
            {
                if (File.Exists(SettingsFile))
                    _settings = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), FrameRateJsonContext.Default.FrameRateSettings);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return _settings ??= new FrameRateSettings();
        }
    }

    public static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Settings, FrameRateJsonContext.Default.FrameRateSettings));
            File.Move(tmp, SettingsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        StopUnwanted(); // off mid game: gone at once
    }

    /// <summary>This game's own setting changed (Game settings), maybe while it runs.</summary>
    public static void OwnSettingChanged(Game game)
    {
        if (Turbo.GameFolder(game) is not { } folder) return;
        lock (Gate)
            if (Following(folder) is { } followed) followed.Own = game.ShowFps;
        StopUnwanted();
    }

    /// <summary>Lets go of the games the counter is off for now, and with none left, of everything: nothing keeps
    /// running. A game set to Always on keeps its counter while it's off for the others.</summary>
    private static void StopUnwanted()
    {
        lock (Gate)
        {
            foreach (var game in Games.Where(g => !g.Wanted)) App.Note($"fps: stopped following {game.Game}{game.Summary}");
            Games.RemoveAll(g => !g.Wanted);
            if (Games.Count > 0) return;
        }
        Shutdown();
    }

    // ---------- Permission ----------

    private const string PerformanceLogUsers = "S-1-5-32-559", Administrators = "S-1-5-32-544";

    /// <summary>Whether Windows lets this launcher read graphics events: it runs as admin, or the user is in
    /// Performance Log Users (as of this sign in). A few microseconds.</summary>
    public static bool HasAccess() => InGroup(PerformanceLogUsers) || InGroup(Administrators);

    /// <summary>Whether frames can be counted for something else than the counter itself (a game that is starting): Windows
    /// allows it, and the counter was turned on at some point, so nothing is counted for anyone who never asked.</summary>
    public static bool CanCount => HasAccess() && File.Exists(SettingsFile);

    /// <summary>Console mode's loading screen is in front of the game: no counter over it, and no frames that count.</summary>
    internal static volatile bool Covered;

    public enum Access { Granted, SignOutNeeded, Declined, Failed }

    /// <summary>
    /// Asks Windows (its permission prompt) to add the user to Performance Log Users, through this program
    /// started as admin with --fps-access (<see cref="RunAccessHelper"/>). The user's own id is passed along:
    /// on an account without admin rights Windows asks for an admin's password, and the helper then runs as
    /// that admin, not as the user.
    /// </summary>
    public static Task<Access> RequestAccessAsync() => Task.Run(() =>
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null) return Access.Failed;
        try
        {
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--fps-access {sid}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (helper is null || !helper.WaitForExit(60_000) || helper.ExitCode != 0)
            {
                App.Note($"fps: access helper failed ({(helper is { HasExited: true } ? helper.ExitCode : -1)})");
                return Access.Failed;
            }
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return Access.Declined; } // "No" on the prompt
        catch (Win32Exception e)
        {
            App.Note($"fps: access helper did not start ({e.NativeErrorCode})");
            return Access.Failed;
        }
        Settings.SignOutPending = true;
        SaveSettings();
        App.Note("fps: added to Performance Log Users, works after the next sign in");
        return HasAccess() ? Access.Granted : Access.SignOutNeeded;
    });

    /// <summary>
    /// SaladLauncher.exe --fps-access &lt;user's SID&gt;, run as admin: adds that account to Performance Log Users.
    /// Only a user account's id is taken (local or Microsoft account S-1-5-21, Entra ID S-1-12-1), and only
    /// this one group. Returns 0 when the account is a member now.
    /// </summary>
    public static int RunAccessHelper(string sid)
    {
        if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal))
            return 87; // ERROR_INVALID_PARAMETER
        nint user = 0, group = 0;
        try
        {
            if (!ConvertStringSidToSidW(sid, out user) || !ConvertStringSidToSidW(PerformanceLogUsers, out group))
                return Marshal.GetLastPInvokeError();
            // The group's name in this copy of Windows' language.
            var name = stackalloc char[256];
            var domain = stackalloc char[256];
            uint nameLength = 256, domainLength = 256;
            if (!LookupAccountSidW(null, group, name, ref nameLength, domain, ref domainLength, out _))
                return Marshal.GetLastPInvokeError();
            var member = user;
            var result = NetLocalGroupAddMembers(null, new string(name), 0, &member, 1);
            return result is 0 or 1378 /* ERROR_MEMBER_IN_ALIAS: already a member */ ? 0 : result;
        }
        finally
        {
            if (user != 0) LocalFree(user);
            if (group != 0) LocalFree(group);
        }
    }

    /// <summary>Windows hasn't been asked for what it needs, or said no: its settings can ask.</summary>
    public static bool NeedsPermission => !HasAccess() && !Settings.SignOutPending;

    /// <summary>What the launch toast says about the counter, or null when there's nothing to say: it's off (or off for
    /// this game), or it's ready and will show once the game draws.</summary>
    private static string? Blocked(Game game, out string? folder)
    {
        folder = null;
        if (!(game.ShowFps ?? Settings.On)) return null;
        if (!HasAccess())
            return Settings.SignOutPending ? "The FPS counter starts after you sign out of Windows and back in"
                                           : "The FPS counter needs permission first, open it in Settings";
        folder = Turbo.GameFolder(game);
        return folder is null ? "The FPS counter can't tell which program is this game, so it stays off this time" : null;
    }

    // ---------- Following games ----------

    private sealed class Followed(string game, string folder, bool? own)
    {
        public string Game = game;
        /// <summary>The game's own setting (Game.ShowFps): null goes by the counter's page.</summary>
        public bool? Own = own;
        public bool Wanted => Own ?? Settings.On;
        public readonly string Folder = folder + Path.DirectorySeparatorChar;
        public readonly GameWatch Watch = new(DateTime.UtcNow, 3, TimeSpan.Zero);
        public HashSet<int> Processes = [];
        public HashSet<string>? LaunchersBefore;
        public readonly FrameCounter.FrameTimes Times = new();
        public readonly bool Turbo = Services.Turbo.Active;

        /// <summary>How the game ran, for launcher.log: what Turbo does for a real game can be read there by
        /// playing the same part with it on and off.</summary>
        public string Summary => Times.Summary() is { } s
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $", {s.Minutes:0.0} min on screen, average {s.Average:0} FPS, 1% low {s.Low:0} FPS, Turbo {(Turbo ? "on" : "off")}")
            : "";
    }

    private static readonly Lock Gate = new();
    private static readonly List<Followed> Games = [];
    private static Thread? _thread;
    private static nint _window;
    private static FrameOverlay? _overlay;

    /// <summary>
    /// Right after a game was started from the launcher: follow it, if the counter is on (its own setting first, else
    /// the counter's page). Returns a line for the launch toast when the counter can't show for this game, else null.
    /// </summary>
    public static string? Follow(Game game)
    {
        if (Blocked(game, out var folder) is { } note) return note;
        if (folder is null) return null; // off
        if (!File.Exists(SettingsFile)) SaveSettings(); // on for one game only: StopLeftoversLater has to know it was ever used
        lock (Gate)
        {
            if (Following(folder) is { } known) Games.Remove(known); // started again: follow it afresh
            Games.Add(new Followed(game.Name, folder, game.ShowFps));
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "FPS counter" };
                _thread.Start();
            }
        }
        App.Note($"fps: following {game.Name} ({folder})");
        return null;
    }

    private static Followed? Following(string folder) =>
        Games.FirstOrDefault(g => g.Folder.Equals(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>Stops everything at once: turned off, or the launcher is closing. Waits for the session to stop
    /// (a few ms), so none is left running after the launcher.</summary>
    public static void Shutdown()
    {
        Thread? thread;
        lock (Gate)
        {
            foreach (var game in Games) App.Note($"fps: stopped following {game.Game}{game.Summary}");
            Games.Clear();
            thread = _thread;
            if (_window != 0) PostMessageW(_window, WmClose, 0, 0);
        }
        thread?.Join(1500);
    }

    /// <summary>
    /// Stops counting sessions a launcher that crashed or was ended left behind (Windows keeps them until they
    /// are stopped or the PC restarts). Only after the counter was ever turned on, ten seconds after the
    /// launcher starts, on a background thread: nothing of it touches the launcher's start.
    /// </summary>
    public static void StopLeftoversLater()
    {
        if (!File.Exists(SettingsFile)) return;
        _ = Task.Delay(10_000).ContinueWith(_ =>
        {
            try
            {
                if (HasAccess()) FrameCounter.StopLeftovers();
            }
            catch (Exception e) { App.Note($"fps: leftover check failed: {e.Message}"); }
        }, TaskScheduler.Default);
    }

    /// <summary>The FPS counter's thread: the counting session, the overlay window and a tick twice a second.</summary>
    private static void Run()
    {
        var error = FrameCounter.Use();
        if (error != 0)
        {
            App.Note($"fps: could not start counting (error {error})");
            lock (Gate) { Games.Clear(); _thread = null; }
            return;
        }
        App.Note("fps: counting");
        try
        {
            _overlay = new FrameOverlay(&WindowProc);
            lock (Gate) _window = _overlay.Window;
            SetTimer(_window, 1, TickMs, 0);
            var message = stackalloc byte[64]; // MSG
            while (GetMessageW(message, 0, 0, 0) > 0)
            {
                TranslateMessage(message);
                DispatchMessageW(message);
            }
        }
        catch (Exception e) { App.Note($"fps: stopped by an error: {e.Message}"); }
        finally
        {
            lock (Gate) { _window = 0; _thread = null; Games.Clear(); }
            _overlay?.Dispose();
            _overlay = null;
            FrameCounter.Done();
            _rates.Clear();
            _shownPid = 0;
            App.Note("fps: stopped");
        }
    }

    private const uint TickMs = 500;
    private const uint WmDestroy = 0x0002, WmClose = 0x0010, WmTimer = 0x0113, WmNcHitTest = 0x0084;
    private static int _ticks;

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WmTimer:
                try { Tick(); }
                catch (Exception e) { App.Note($"fps: tick failed: {e.Message}"); }
                return 0;
            case WmNcHitTest:
                return -1; // HTTRANSPARENT: clicks go to the game
            case WmClose:
                KillTimer(window, 1);
                DestroyWindow(window);
                return 0;
            case WmDestroy:
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    /// <summary>Twice a second: which game is in front and how fast it draws. Every fourth tick (2 s), which
    /// programs belong to each game and whether it's still running, like Turbo's watch.</summary>
    private static void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        if (_ticks++ % 4 == 0 && !Watch(now))
        {
            _overlay?.Hide();
            PostMessageW(_window, WmClose, 0, 0);
            return;
        }
        _timing = default;
        Show(now);
        FrameCounter.Time(_timing.Pid, _timing.Times);
    }

    /// <summary>The program the counter is showing right now, and where its frame times go.</summary>
    private static (int Pid, FrameCounter.FrameTimes? Times) _timing;

    /// <summary>Finds each followed game's programs and drops the games that closed. False when none are left.</summary>
    private static bool Watch(long now)
    {
        var processes = Native.ProcessPaths();
        var self = Environment.ProcessPath;
        lock (Gate)
        {
            foreach (var game in Games.ToList())
            {
                game.LaunchersBefore ??= processes.Select(p => p.Path).Where(Turbo.IsStoreLauncher).ToHashSet(StringComparer.OrdinalIgnoreCase);
                game.Processes = processes.Where(p => p.Path.StartsWith(game.Folder, StringComparison.OrdinalIgnoreCase)
                                                      && !p.Path.Equals(self, StringComparison.OrdinalIgnoreCase))
                                          .Select(p => p.Pid).ToHashSet();
                var launcherOpened = processes.Any(p => Turbo.IsStoreLauncher(p.Path) && !game.LaunchersBefore.Contains(p.Path));
                var state = game.Watch.Check(DateTime.UtcNow, game.Processes.Count > 0, launcherOpened);
                if (state is GameWatch.State.Over or GameWatch.State.NeverStarted)
                {
                    App.Note($"fps: {game.Game} {(state == GameWatch.State.Over ? "closed" : "never started")}{game.Summary}");
                    Games.Remove(game);
                }
            }
            FrameCounter.Prune(now);
            return Games.Count > 0;
        }
    }

    // ---------- What to show ----------

    /// <summary>The program the counter shows, and its last few counts (a second's worth).</summary>
    private static int _shownPid;
    private static readonly List<(FrameCounter.Count Count, bool Runtime)> _rates = [];
    private const int Samples = 3; // now and the two ticks before: frames over the last second

    private static void Show(long now)
    {
        var settings = Settings;
        var front = GetForegroundWindow();
        if (front == 0 || IsIconic(front) || Covered || _overlay is null) // turned off: the game isn't followed any more (StopUnwanted)
        {
            _overlay?.Hide();
            return;
        }
        GetWindowThreadProcessId(front, out var frontPid);

        // The program in front must be one of a followed game's. If it doesn't draw itself (a game whose window
        // and drawing are two programs), the game's busiest program counts instead.
        int pid;
        Followed? game;
        lock (Gate)
        {
            game = Games.FirstOrDefault(g => g.Processes.Contains(frontPid));
            if (game is null)
            {
                _overlay.Hide();
                return;
            }
            pid = Fresh(frontPid, now) ? frontPid
                : game.Processes.Where(p => Fresh(p, now)).OrderByDescending(p => FrameCounter.For(p)?.Count.Frames ?? 0)
                      .FirstOrDefault(frontPid);
        }

        if (FrameCounter.For(pid) is not { } sample || now - sample.Count.At > Stopwatch.Frequency * 5)
        {
            _overlay.Hide(); // hasn't drawn for a while (or ever): nothing to count
            return;
        }
        if (pid != _shownPid) _rates.Clear();
        _shownPid = pid;
        if (_rates.Count > 0 && _rates[^1].Runtime != sample.Runtime) _rates.Clear(); // counted another way now
        _rates.Add(sample);
        if (_rates.Count > Samples) _rates.RemoveAt(0);
        if (_rates.Count < 2)
        {
            _overlay.Hide(); // the first half second: no rate yet
            return;
        }

        // Frames between the last frame of the oldest count and the last frame of the newest, over the time
        // between those two frames: exact, whatever the delay before events arrive.
        var (first, last) = (_rates[0].Count, _rates[^1].Count);
        double fps = 0;
        if (now - last.At < Stopwatch.Frequency * 3 / 2 && last.At > first.At)
            fps = (last.Frames - first.Frames) * (double)Stopwatch.Frequency / (last.At - first.At);

        if (!Area(front, out var area))
        {
            _overlay.Hide();
            return;
        }
        var monitor = MonitorFromWindow(front, 2 /* nearest */);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        _overlay.Show((int)Math.Round(fps), area, settings.Corner, scale * TextScale);
        _timing = (pid, game.Times);
    }

    /// <summary>Drew a frame in the last two seconds.</summary>
    private static bool Fresh(int pid, long now) =>
        FrameCounter.For(pid) is { } c && now - c.Count.At < Stopwatch.Frequency * 2;

    /// <summary>The game's client area on screen (no title bar or borders), kept inside the window's own bounds.
    /// False for a window too small to be a game (a splash screen or a tool window).</summary>
    private static bool Area(nint window, out FrameOverlay.Rect area)
    {
        area = default;
        FrameOverlay.Rect client;
        if (!GetClientRect(window, &client)) return false;
        var topLeft = new FrameOverlay.Point();
        var bottomRight = new FrameOverlay.Point { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(window, &topLeft) || !ClientToScreen(window, &bottomRight)) return false;
        area = new FrameOverlay.Rect { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y };
        FrameOverlay.Rect bounds;
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, &bounds, (uint)sizeof(FrameOverlay.Rect)) == 0)
        {
            area.Left = Math.Max(area.Left, bounds.Left);
            area.Top = Math.Max(area.Top, bounds.Top);
            area.Right = Math.Min(area.Right, bounds.Right);
            area.Bottom = Math.Min(area.Bottom, bounds.Bottom);
        }
        return area.Right - area.Left >= 320 && area.Bottom - area.Top >= 200;
    }

    // ---------- Windows ----------

    private static bool InGroup(string sid)
    {
        if (!ConvertStringSidToSidW(sid, out var group)) return false;
        try { return CheckTokenMembership(0, group, out var member) && member; }
        finally { LocalFree(group); }
    }

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSidToSidW(string sid, out nint result);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CheckTokenMembership(nint token, nint sid, [MarshalAs(UnmanagedType.Bool)] out bool member);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupAccountSidW(string? system, nint sid, char* name, ref uint nameLength, char* domain,
                                                  ref uint domainLength, out int use);

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NetLocalGroupAddMembers(string? server, string group, uint level, nint* members, uint count);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int pid);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, FrameOverlay.Rect* rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, FrameOverlay.Point* point);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, void* value, uint size);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint window, nuint id, uint ms, nint callback);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint window, nuint id);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(void* message, nint window, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(void* message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(void* message);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
}

public sealed class FrameRateSettings
{
    public bool On { get; set; }
    public FrameCorner Corner { get; set; } = FrameCorner.TopLeft;
    /// <summary>Windows added the user to Performance Log Users; it takes effect at the next sign in.</summary>
    public bool SignOutPending { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(FrameRateSettings))]
internal sealed partial class FrameRateJsonContext : JsonSerializerContext;
