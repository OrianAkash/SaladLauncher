using System.Diagnostics;

namespace GameLauncher.Services;

/// <summary>
/// Which apps Turbo may close, and which it never touches. Turbo settings shows both: the ones that can be picked, and the
/// ones next to the clock that stay open, each with its reason. What belongs to Windows (Bluetooth, Windows Security) isn't
/// in the list at all, and launchers have a switch of their own.
/// </summary>
public static partial class Turbo
{
    private const string ForGames = "Games start through it", ForVoice = "Keeps your voice chat going", ForSafety = "Protects your PC",
        ForGraphics = "Runs your graphics card", ForSound = "Runs your sound", ForDevices = "Runs your mouse, keyboard or headset",
        ForOnline = "Online games need it", ForRecording = "Records or streams your games", OfWindows = "";

    /// <summary>Program names that can't be picked, with the reason the settings give.</summary>
    private static readonly Dictionary<string, string> NeverClose = Names(
        (ForGames, ["gamelauncher", "saladlauncher",
            "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "epicwebhelper", "eadesktop", "eabackgroundservice",
            "origin", "galaxyclient", "galaxyclienthelper", "upc", "ubisoftconnect", "uplay", "battle.net", "agent",
            "riotclientservices", "riotclientux", "xboxpcapp", "xboxpcappft", "xboxpcappce", "xboxpctray", "gamingservices",
            "playnite.desktopapp"]),
        (ForVoice, ["discord", "discordptb", "discordcanary", "ts3client_win64", "teamspeak", "mumble"]),
        (ForSafety, ["msmpeng", "securityhealthsystray", "mbam", "mbamtray", "avastui", "avgui", "bdagent", "avp", "nortonui", "egui"]),
        (ForGraphics, ["nvcontainer", "nvidia app", "nvidia share", "nvidia overlay", "amdrsserv", "radeonsoftware"]),
        (ForSound, ["rtkaudioservice"]),
        (ForDevices, ["lghub", "razer synapse 3", "razersynapse", "icue", "steelseriesgg", "steelseriesengine"]),
        (ForOnline, ["easyanticheat", "easyanticheat_eos", "beservice", "vgtray", "faceit", "faceitclient"]),
        (ForRecording, ["obs64", "obs32"]),
        (OfWindows, ["explorer", "taskmgr", "applicationframehost", "systemsettings", "textinputhost", "shellexperiencehost",
            "startmenuexperiencehost", "searchhost", "lockapp", "widgets", "gamebar", "gamebarftserver"]));

    private static Dictionary<string, string> Names(params (string Why, string[] Programs)[] groups) =>
        groups.SelectMany(g => g.Programs.Select(p => (p, g.Why))).ToDictionary(p => p.p, p => p.Why, StringComparer.OrdinalIgnoreCase);

    /// <summary>Where drivers, their control panels and anti cheat are, whatever their programs are called, with the name people
    /// know them by. In front of KeepSpeedPlaces, which takes them in: these are filled in the order they are written.</summary>
    private static readonly (string Place, string Name, string Why)[] DriverPlaces =
    [
        (@"\Riot Vanguard\", "Riot Vanguard", ForOnline), ("EasyAntiCheat", "Easy Anti Cheat", ForOnline), ("BattlEye", "BattlEye", ForOnline),
        (@"\NVIDIA Corporation\", "NVIDIA", ForGraphics), (@"\NVIDIACorp.", "NVIDIA", ForGraphics),
        (@"\AMD\", "AMD Software", ForGraphics), (@"\AdvancedMicroDevicesInc", "AMD Software", ForGraphics),
        (@"\LGHUB\", "Logitech G HUB", ForDevices), (@"\Razer\", "Razer", ForDevices), (@"\Corsair\", "Corsair", ForDevices), (@"\SteelSeries\", "SteelSeries", ForDevices),
        (@"\RealtekSemiconductorCorp.", "Realtek", ForSound), (@"\DolbyLaboratories.", "Dolby", ForSound), (@"\DTSInc.", "DTS", ForSound),
    ];

    private static bool IsDriver(string path) => DriverPlaces.Any(d => path.Contains(d.Place, StringComparison.OrdinalIgnoreCase));

    private static readonly string WindowsFolder =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;

    /// <summary>Windows' own programs, also the ones it brings as Store apps: they are all signed with this.</summary>
    private static bool IsWindows(string path) =>
        path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
        || (StoreApps.IsStoreApp(path) && path.Contains(@"_cw5n1h2txyewy\", StringComparison.OrdinalIgnoreCase));

    private static bool IsThisLauncher(string path) =>
        path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).StartsWith("SaladLauncher", StringComparison.OrdinalIgnoreCase);

    private static bool MayClose(string path) =>
        !NeverClose.ContainsKey(Path.GetFileNameWithoutExtension(path)) && !IsDriver(path) && !IsWindows(path) && !IsThisLauncher(path);

    // ---------- What the settings show ----------

    /// <param name="Id">What the settings keep: the program file, or the id of an app from the Store (StoreApps).</param>
    /// <param name="File">The program file, for its picture. Empty when it isn't known.</param>
    /// <param name="Note">Something to know about picking it, or why it stays open.</param>
    /// <param name="Stays">It can't be picked.</param>
    public sealed record OpenApp(string Id, string Name, string File, string Note = "", bool Stays = false);

    /// <summary>The apps Turbo settings lists: the ones that may be closed and are open now, with a window or only next to the
    /// clock, then the ones picked before that aren't open, and last the ones next to the clock that stay.</summary>
    public static List<OpenApp> AppList()
    {
        var tray = TrayApps.Known();
        var running = Native.ProcessPaths();
        var windows = Native.AppWindows().Select(w => w.Pid).ToHashSet();

        var pick = new Dictionary<string, OpenApp>(StringComparer.OrdinalIgnoreCase);
        var stay = new Dictionary<string, OpenApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, path) in running)
        {
            var closes = windows.Contains(pid) ? MayClose(path) : MayQuit(path, tray);
            if (closes && Native.MayEnd(pid))
            {
                if (!StoreApps.IsStoreApp(path)) pick.TryAdd(path, Listed(path, path));
                else if (StoreApps.IdOf(pid, path) is { } id) pick.TryAdd(id, Listed(id, path));
            }
            else if ((closes || tray.Contains(path)) && WhyItStays(pid, path) is { } why)
                stay.TryAdd(IsDriver(path) ? why.Name : path, new OpenApp(path, why.Name, path, why.Why, Stays: true)); // a driver can have several programs there
        }
        foreach (var id in Settings.Apps.Where(a => !pick.ContainsKey(a) && CanPick(a)))
            pick[id] = Listed(id, StoreApps.IsId(id) ? "" : id);

        foreach (var app in pick.Values) stay.Remove(app.File); // it runs more than once, and one of them has the window
        return [.. ByName(pick.Values), .. ByName(stay.Values)];

        static IEnumerable<OpenApp> ByName(IEnumerable<OpenApp> apps) => apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
        static bool CanPick(string app) => StoreApps.IsId(app) ? StoreApps.Find(app) is not null : File.Exists(app) && MayClose(app);
        static OpenApp Listed(string id, string path)
        {
            var name = (StoreApps.IsId(id) ? StoreApps.NameOf(id) : null) ?? AppName(path);
            var works = name == "Claude" || Path.GetFileNameWithoutExtension(path).Equals("claude", StringComparison.OrdinalIgnoreCase);
            return new OpenApp(id, name, path, works ? "What it is working on stops too" : "");
        }
    }

    /// <summary>Why an app next to the clock can't be picked, and what to call it. Null for one the list leaves out.</summary>
    private static (string Name, string Why)? WhyItStays(int pid, string path)
    {
        if (IsWindows(path) || IsThisLauncher(path) || IsStoreLauncher(path) || Store.All.Any(s => s.IsMain(path))) return null;
        foreach (var d in DriverPlaces)
            if (path.Contains(d.Place, StringComparison.OrdinalIgnoreCase)) return (d.Name, d.Why);
        var program = Path.GetFileNameWithoutExtension(path);
        var why = NeverClose.TryGetValue(program, out var reason) ? reason
                : Browsers.Contains(program) ? "Closes only when it has a window"
                : Hosts.Contains(program) ? "Other programs run in it"
                : !Native.MayEnd(pid) ? "Runs as administrator"
                : "";
        return why.Length == 0 ? null : (AppName(path), why);
    }

    /// <summary>The launchers that are open now, for the row with their switch.</summary>
    public static List<string> OpenLaunchers() => Store.Open(Native.ProcessPaths()).Select(o => o.Store.Name).ToList();

    public static string AppName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileDescription?.Trim() is { Length: > 0 } description) return description;
            if (info.ProductName?.Trim() is { Length: > 0 } product) return product;
        }
        catch (Exception e) when (e is IOException or FileNotFoundException or ArgumentException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    // ---------- What keeps its speed ----------

    /// <summary>More that never gets slowed: things whose work has to be on time while a game runs.</summary>
    private static readonly HashSet<string> KeepSpeed = new(StringComparer.OrdinalIgnoreCase)
    {
        // music
        "spotify", "applemusic", "itunes", "tidal", "amazon music", "vlc", "foobar2000", "musicbee", "aimp",
        // controllers, keys and macros
        "ds4windows", "rewasd", "rewasdengine", "betterjoy", "betterjoyforcemu", "joytokey", "x360ce", "autohotkey", "autohotkey64",
        "logioptionsplus", "logioptionsplus_agent",
        // VR
        "vrserver", "vrcompositor", "vrmonitor", "ovrserver_x64", "oculusclient", "virtualdesktop.streamer",
        // streaming, recording and frame pacing
        "streamlabs obs", "streamlabs desktop", "sunshine", "parsecd", "rtss", "rtsshooksloader64", "msiafterburner", "losslessscaling",
        "capframex", "specialk", "skif", "medal", "nvidia broadcast",
        // cooling
        "fancontrol", "argusmonitor", "hwinfo64",
        // voice
        "zoom", "ms-teams", "whatsapp", "telegram", "slack",
    };

    private static readonly string[] KeepSpeedPlaces = [@"\Steam\", @"\Rockstar Games\", .. DriverPlaces.Select(d => d.Place)];

    /// <summary>Whether a program is never slowed: Windows, this launcher, launchers and stores, voice chat, music,
    /// input, VR, streaming, cooling, drivers, security and anti cheat.</summary>
    internal static bool KeepsItsSpeed(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return NeverClose.ContainsKey(name)
               || KeepSpeed.Contains(name)
               || IsThisLauncher(path)
               || path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
               || IsStoreLauncher(path)
               || KeepSpeedPlaces.Any(p => path.Contains(p, StringComparison.OrdinalIgnoreCase));
    }
}
