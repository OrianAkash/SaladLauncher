namespace GameLauncher;

/// <summary>
/// Starts the launcher (Salad Launcher), or with --turbo-services only the Turbo services helper (Services/Turbo.cs), which
/// runs with admin rights, has no window and never loads the UI. --turbo-guard is the same without admin rights: it puts
/// everything back if the launcher goes away mid game. --quiet-guard and --quiet-restore do that for the notifications
/// console mode keeps quiet (Services/DoNotDisturb.cs). --fps-access is the same kind of helper for the FPS
/// counter (Services/FrameRate.cs): it adds the user to Performance Log Users and exits. Otherwise, unless a launcher is
/// already running (Services/OneCopy.cs), the same as the Main that the XAML compiler would generate.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--turbo-services")
            return Services.Turbo.RunServicesHelper(args[1], dryRun: args.Contains("--dry-run"));
        if (args.Length >= 2 && args[0] == "--turbo-guard" && int.TryParse(args[1], out var launcher))
            return Services.Turbo.RunGuard(launcher);
        if (args.Length >= 2 && args[0] == Services.DoNotDisturb.GuardArgument && int.TryParse(args[1], out var console))
            return Services.DoNotDisturb.RunGuard(console);
        if (args.Length >= 1 && args[0] == Services.DoNotDisturb.RestoreArgument)
        {
            if (args.Length >= 2) Environment.SetEnvironmentVariable("GAMELAUNCHER_DATA", args[1]); // a copy with a folder of its own
            return Services.DoNotDisturb.RunRestore();
        }
        if (args.Length >= 2 && args[0] == "--fps-access")
            return Services.FrameRate.RunAccessHelper(args[1]);

        // The installer and updater start the launcher with their own arguments (installed, updated, uninstalling):
        // Velopack handles those and exits at once. A normal start skips Velopack here, which saves about 15 ms;
        // the rest of its start work runs later in the background (Updater.CheckAsync).
        if (Services.Updater.IsHookStart(args)) Services.Updater.RunVelopack();
        if (Services.OneCopy.HandOver(args)) return 0; // already running, maybe in the tray: that one comes up instead
        Services.Updater.PrepareProcess();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(p =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
