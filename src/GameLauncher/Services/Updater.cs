using Velopack;
using Velopack.Sources;

namespace GameLauncher.Services;

/// <summary>
/// Updates from the GitHub Releases page (Velopack). Only an installed launcher updates itself: a copy run straight
/// from a build folder has nothing to update and never asks. All of it runs on the thread pool and only once the
/// window is up, so it never makes starting the launcher slower.
/// </summary>
public static class Updater
{
    public const string RepoUrl = "https://github.com/OrianAkash/SaladLauncher";

    /// <summary>
    /// The id the installer gives the Start menu and desktop shortcuts: Velopack's "velopack." plus the package id
    /// (--packId in .github/workflows/release.yml). The running launcher must carry the same id, or the taskbar
    /// shows a pinned launcher and the running one as two separate buttons.
    /// </summary>
    private const string AppUserModelId = "velopack.SaladLauncher";

    private static bool _velopackRan;

    /// <summary>Started by the installer or updater for one of its steps, not by a person.</summary>
    public static bool IsHookStart(string[] args) =>
        args.Length >= 2 && (args[0].StartsWith("--veloapp-", StringComparison.OrdinalIgnoreCase)
                          || args[0].StartsWith("--squirrel-", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Velopack's start code: runs an installer step and exits, or on a normal start tidies old downloads. An
    /// update that was downloaded but not taken is never installed by itself here: it waits for the Update
    /// button, so a start is never held up by an install. Once per process.
    /// </summary>
    public static void RunVelopack()
    {
        if (_velopackRan) return;
        _velopackRan = true;
        VelopackApp.Build().SetAutoApplyOnStartup(false)
            // Uninstalling: take "Start with Windows" out of the startup list too, and if that ended console mode (and its
            // guard with it), notifications go back first.
            .OnBeforeUninstallFastCallback(_ =>
            {
                PcControls.AtSignIn = PcControls.SignIn.Nothing;
                DoNotDisturb.RunRestore();
            })
            .Run();
    }

    /// <summary>
    /// The little Velopack's start code would do that has to happen before the window exists: the taskbar id of an
    /// installed copy (its Update.exe sits one folder up). Its start flags are cleared so games started from here
    /// don't inherit them.
    /// </summary>
    public static void PrepareProcess()
    {
        Environment.SetEnvironmentVariable("VELOPACK_FIRSTRUN", null);
        Environment.SetEnvironmentVariable("VELOPACK_RESTART", null);
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe")))
            Native.SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
    }

    public enum State
    {
        /// <summary>Not an installed copy (a build folder), so there is nothing to update.</summary>
        NotInstalled,
        UpToDate,
        /// <summary>A newer version is downloaded and waiting for a restart.</summary>
        Ready,
        /// <summary>Offline, GitHub busy, or the download broke. Tried again on the next check.</summary>
        Failed,
    }

    private static UpdateManager? _manager;
    private static VelopackAsset? _ready;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Known after the first check: null until then.</summary>
    public static bool? IsInstalled { get; private set; }

    /// <summary>The version in use, "1.6.1".</summary>
    public static string Version { get; } = typeof(Updater).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>The version of the update that is ready.</summary>
    public static string? ReadyVersion => _ready?.Version?.ToString();

    /// <summary>
    /// Asks GitHub for a newer release and downloads it, if there is one. Velopack fetches only the difference
    /// from this version when it can. A release that is already downloaded is not fetched again.
    /// </summary>
    /// <param name="downloading">Told how far a download is, 0 to 100, on the thread pool.</param>
    public static Task<State> CheckAsync(Action<int>? downloading = null) => Task.Run(async () =>
    {
        await Gate.WaitAsync();
        try
        {
            RunVelopack(); // the start work skipped in Program.Main, here off the UI thread
            var manager = _manager ??= Create();
            IsInstalled = manager.IsInstalled;
            if (!manager.IsInstalled) return State.NotInstalled;
            try
            {
                if (await manager.CheckForUpdatesAsync() is not { } info) return _ready is null ? State.UpToDate : State.Ready;
                await manager.DownloadUpdatesAsync(info, downloading);
                _ready = info.TargetFullRelease;
                return State.Ready;
            }
            catch (Exception e)
            {
                App.Note($"update: check failed, {e.GetType().Name}: {e.Message}");
                // Offline now, but a release downloaded earlier is still good to install.
                _ready ??= manager.UpdatePendingRestart;
                return _ready is null ? State.Failed : State.Ready;
            }
        }
        catch (Exception e)
        {
            App.Note($"update: {e.GetType().Name}: {e.Message}");
            return State.Failed;
        }
        finally { Gate.Release(); }
    });

    /// <summary>
    /// Hands the update to Velopack's updater, which waits for this launcher to close, swaps in the new version
    /// and starts it again. The caller closes the window right after, the normal way, so nothing is cut off.
    /// </summary>
    /// <param name="toConsole">It comes back into console mode, and the updater shows no window of its own meanwhile:
    /// a controller could not answer it.</param>
    public static bool InstallAfterExit(bool toConsole = false)
    {
        if (_manager is not { } manager || _ready is not { } ready) return false;
        manager.WaitExitThenApplyUpdates(ready, silent: toConsole, restart: true, restartArgs: toConsole ? [PcControls.ConsoleArgument] : null);
        return true;
    }

    private static UpdateManager Create()
    {
        // For testing without GitHub: a folder (or web address) that holds releases made with vpk pack.
        var test = Environment.GetEnvironmentVariable("GAMELAUNCHER_UPDATE_SOURCE");
        return string.IsNullOrEmpty(test)
            ? new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false))
            : new UpdateManager(test);
    }
}
