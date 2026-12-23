using Microsoft.UI.Xaml;

namespace GameLauncher;

public partial class App : Application
{
    private Window? _window;

    public static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");

    /// <summary>Started with Windows to wait in the tray: no window until it is asked for.</summary>
    public static readonly bool StartsInTray = Environment.GetCommandLineArgs().Contains(Services.PcControls.TrayArgument);

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => LogCrash(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            if (!StartsInTray) _window.Activate();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            throw;
        }
    }

    private static readonly System.Threading.Lock NoteGate = new();

    /// <summary>
    /// One line in launcher.log: what each start did (cache, scan, art) and when the window closed, so a
    /// start that went wrong can be looked at afterwards. Kept small: cleared past 100 KB.
    /// </summary>
    public static void Note(string line, bool wait = false)
    {
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}\n";
        var write = Task.Run(() =>
        {
            lock (NoteGate)
            {
                try
                {
                    Directory.CreateDirectory(DataDir);
                    var file = Path.Combine(DataDir, "launcher.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 100_000) File.Delete(file);
                    File.AppendAllText(file, text);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        });
        if (wait) write.Wait(500); // closing: the process may end before a background write
    }

    /// <summary>Writes crashes to %LOCALAPPDATA%\GameLauncher\crash.log so they can be diagnosed.</summary>
    public static void LogCrash(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "crash.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch (IOException) { }
    }
}
