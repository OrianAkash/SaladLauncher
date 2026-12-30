using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLauncher.Services;

/// <summary>
/// The PC controls console mode's quick menu offers, so a couch never needs the mouse: the speaker volume,
/// sleep, restart and shut down, and starting Salad Launcher in console mode with Windows.
/// </summary>
internal static unsafe partial class PcControls
{
    // ---------- Volume (Windows' own master volume, through Core Audio) ----------

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);

    private static readonly Guid DeviceEnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid DeviceEnumeratorId = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid EndpointVolumeId = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private static void Release(nint unknown)
    {
        if (unknown != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)unknown)[2])(unknown);
    }

    /// <summary>The default speakers' volume control (IAudioEndpointVolume), or 0. Asked afresh each time:
    /// the default speakers can change (headphones plugged in). Call it on the window's thread.</summary>
    private static nint Speakers()
    {
        nint enumerator = 0, device = 0, volume = 0;
        try
        {
            Guid clsid = DeviceEnumeratorClass, iid = DeviceEnumeratorId, volumeId = EndpointVolumeId;
            if (CoCreateInstance(&clsid, 0, 1 /* in process */, &iid, &enumerator) < 0) return 0;
            // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, eMultimedia, out device)
            var vt = *(nint**)enumerator;
            if (((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)vt[4])(enumerator, 0, 1, &device) < 0) return 0;
            // IMMDevice::Activate(IID_IAudioEndpointVolume, CLSCTX_ALL, null, out volume)
            vt = *(nint**)device;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)vt[3])(device, &volumeId, 0x17, 0, &volume) < 0) return 0;
            return volume;
        }
        catch (Exception) { return 0; }
        finally
        {
            Release(device);
            Release(enumerator);
        }
    }

    /// <summary>Tests (dry run): what the volume was set to; the PC's own stays as it is.</summary>
    private static float? _pretendVolume;
    private static bool? _pretendMuted;

    /// <summary>The volume, 0 to 1, and whether it is muted; null when there are no speakers.</summary>
    public static (float Level, bool Muted)? Volume()
    {
        if (_pretendVolume is { } pretend) return (pretend, _pretendMuted ?? false);
        var v = Speakers();
        if (v == 0) return null;
        try
        {
            var vt = *(nint**)v;
            float level;
            int muted;
            if (((delegate* unmanaged[Stdcall]<nint, float*, int>)vt[9])(v, &level) < 0) return null; // GetMasterVolumeLevelScalar
            if (((delegate* unmanaged[Stdcall]<nint, int*, int>)vt[15])(v, &muted) < 0) muted = 0;   // GetMute
            return (level, _pretendMuted ?? muted != 0);
        }
        finally { Release(v); }
    }

    /// <summary>Sets the volume (0 to 1), and unmutes: turning it up should be heard.</summary>
    public static void SetVolume(float level)
    {
        if (DryRun) { (_pretendVolume, _pretendMuted) = (Math.Clamp(level, 0, 1), false); return; }
        var v = Speakers();
        if (v == 0) return;
        try
        {
            var vt = *(nint**)v;
            ((delegate* unmanaged[Stdcall]<nint, float, Guid*, int>)vt[7])(v, Math.Clamp(level, 0, 1), null); // SetMasterVolumeLevelScalar
            ((delegate* unmanaged[Stdcall]<nint, int, Guid*, int>)vt[14])(v, 0, null);                         // SetMute(false)
        }
        finally { Release(v); }
    }

    /// <summary>Mutes, or back to the volume it had.</summary>
    public static void SetMuted(bool muted)
    {
        if (DryRun) { _pretendMuted = muted; return; }
        var v = Speakers();
        if (v == 0) return;
        try { ((delegate* unmanaged[Stdcall]<nint, int, Guid*, int>)(*(nint**)v)[14])(v, muted ? 1 : 0, null); } // SetMute
        finally { Release(v); }
    }

    // ---------- Sleep, restart, shut down ----------

    [LibraryImport("powrprof.dll")]
    private static partial byte SetSuspendState(byte hibernate, byte force, byte wakeupEventsDisabled);

    public enum Power { Sleep, Restart, ShutDown }

    /// <summary>Tests set GAMELAUNCHER_POWER_DRYRUN=1: nothing of the PC is changed. Sleep, restart and shut down, another sound
    /// output and HDR are only written to the log, and the volume and Start with Windows only change in the menu.</summary>
    private static bool DryRun => Environment.GetEnvironmentVariable("GAMELAUNCHER_POWER_DRYRUN") == "1";

    public static void Do(Power action)
    {
        // Windows' own shutdown program. /f: without it an app that asks whether to save, or hangs, holds everything up on a
        // screen only a mouse can answer. The question before this says what that costs (ConsoleView.AskPower).
        var how = action switch { Power.Restart => "/r /f /t 0", Power.ShutDown => "/s /f /t 0", _ => null };
        App.Note($"power: {action}{(how is null ? "" : $" {how}")}{(DryRun ? " (dry run, nothing done)" : "")}", wait: true);
        if (DryRun) return;
        switch (action)
        {
            case Power.Sleep:
                SetSuspendState(0, 0, 0);
                break;
            case Power.Restart:
            case Power.ShutDown:
                Process.Start(new ProcessStartInfo("shutdown.exe", how!)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                })?.Dispose();
                break;
        }
    }

    // ---------- Start with Windows ----------

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Salad Launcher";

    public enum SignIn { Nothing, Console, Tray }

    /// <summary>In the order the settings list them.</summary>
    public static readonly SignIn[] SignInChoices = [SignIn.Nothing, SignIn.Tray, SignIn.Console];

    private static SignIn? _pretendSignIn; // tests (dry run)

    /// <summary>What Salad Launcher does when you sign in to Windows: nothing, open in console mode,
    /// or wait in the tray for the shortcut. One choice in the settings, on the desktop and in console mode: it is one line
    /// in your own startup list, no admin rights, and it shows in Task Manager's Startup apps like any other.</summary>
    public static SignIn AtSignIn
    {
        get
        {
            if (_pretendSignIn is { } pretend) return pretend;
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(RunValue) is not string command
                || !command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase)) return SignIn.Nothing;
            return command.EndsWith(TrayArgument, StringComparison.Ordinal) ? SignIn.Tray : SignIn.Console;
        }
        set
        {
            if (DryRun) { _pretendSignIn = value; return; }
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                if (value == SignIn.Nothing) key.DeleteValue(RunValue, throwOnMissingValue: false);
                else key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" {(value == SignIn.Tray ? TrayArgument : ConsoleArgument)}");
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
    }

    /// <summary>On the command line: open straight into console mode.</summary>
    public const string ConsoleArgument = "--console";

    /// <summary>On the command line: start in the tray, with no window until it is asked for.</summary>
    public const string TrayArgument = "--tray";

    // ---------- Console mode's own settings ----------

    private static readonly string SettingsFile = Path.Combine(App.DataDir, "console.json");
    private static ConsoleSettings? _settings;

    public static ConsoleSettings Settings
    {
        get
        {
            if (_settings is not null) return _settings;
            try
            {
                if (File.Exists(SettingsFile))
                    _settings = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), ConsoleJsonContext.Default.ConsoleSettings);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return _settings ??= new ConsoleSettings();
        }
    }

    public static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Settings, ConsoleJsonContext.Default.ConsoleSettings));
            File.Move(tmp, SettingsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class ConsoleSettings
{
    /// <summary>"Start in Console Mode": opening the launcher, also out of the tray, goes straight there.</summary>
    public bool StartInConsole { get; set; }

    /// <summary>Console mode's sounds.</summary>
    public bool Sounds { get; set; } = true;

    /// <summary>Console mode's music: the focused game's own, else the launcher's theme.</summary>
    public bool Music { get; set; } = true;

    /// <summary>The controller vibrates lightly when a game starts and at the end of a row.</summary>
    public bool Vibration { get; set; } = true;

    /// <summary>The opening, the first time console mode comes on in a run of the launcher.</summary>
    public bool StartupAnimation { get; set; } = true;

    /// <summary>Pictures and a clock instead of the menus once nobody has touched anything for two minutes.</summary>
    public bool IdleScreen { get; set; } = true;

    /// <summary>Minutes until the PC goes to sleep by itself in console mode. 0, never, until somebody picks one.</summary>
    public int SleepAfter { get; set; }

    public static readonly int[] SleepChoices = [0, 15, 30, 60, 120];

    public static string SleepText(int minutes) => minutes switch { <= 0 => "Off", 60 => "1 hour", 120 => "2 hours", _ => $"{minutes} minutes" };
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ConsoleSettings))]
internal sealed partial class ConsoleJsonContext : JsonSerializerContext;
