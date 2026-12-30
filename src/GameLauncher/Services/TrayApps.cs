using Microsoft.Win32;

namespace GameLauncher.Services;

/// <summary>
/// Apps next to the clock: which programs put an icon there, and what starts one again the way Windows does at sign in,
/// which is straight to the tray for most of them.
/// </summary>
internal static class TrayApps
{
    /// <summary>
    /// The program files that have had an icon next to the clock. Windows 11 keeps that list for its own settings page
    /// (Other system tray icons). It has no list of the icons there right now, so a program counts when it is on that list
    /// and runs. Before Windows 11 there is no such list, and the programs that start with Windows stand in for it.
    /// </summary>
    public static HashSet<string> Known()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (TestList is not null) { known.UnionWith(TestLines("icon ")); return known; }
        try
        {
            using var icons = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            foreach (var name in icons?.GetSubKeyNames() ?? [])
            {
                using var icon = icons!.OpenSubKey(name);
                if (icon?.GetValue("ExecutablePath") is string { Length: > 3 } path && FullPath(path) is { } full) known.Add(full);
            }
        }
        catch (Exception e) when (Unreadable(e)) { }
        if (known.Count == 0)
            foreach (var command in StartCommands()) known.Add(command.File);
        return known;
    }

    private static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    /// <summary>Tests: a file with lines "icon &lt;program&gt;" and "run &lt;command&gt;" stands in for what Windows has written down.</summary>
    private static readonly string? TestList = Environment.GetEnvironmentVariable("GAMELAUNCHER_TESTTRAY");

    private static IEnumerable<string> TestLines(string kind) =>
        File.ReadLines(TestList!).Where(l => l.StartsWith(kind, StringComparison.Ordinal)).Select(l => l[kind.Length..]);

    // Windows writes the usual folders as their ids: {6D809377-...}\Example\Example.exe
    private static readonly Dictionary<string, string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["{905E63B6-C1BF-494E-B29C-65B732D3D21A}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.GetFolderPath(Environment.SpecialFolder.System),
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
    };

    private static string? FullPath(string path)
    {
        if (!path.StartsWith('{')) return path;
        var end = path.IndexOf('}') + 1;
        return end > 0 && Folders.TryGetValue(path[..end], out var folder) ? folder + path[end..] : null;
    }

    // ---------- Starting one again ----------

    /// <summary>What Windows runs at sign in for this program, or null. Also when that is another program that starts it
    /// (Discord's Update.exe), or when the user has turned it off in Task Manager: the command is right all the same.</summary>
    /// <param name="starter">The name of a program next to it that starts it, when that is known.</param>
    public static (string File, string Arguments)? StartCommand(string path, string? starter = null)
    {
        var commands = StartCommands();
        foreach (var c in commands)
            if (c.File.Equals(path, StringComparison.OrdinalIgnoreCase)) return c;
        var folder = Path.GetDirectoryName(path) + Path.DirectorySeparatorChar;
        foreach (var c in commands)
        {
            var own = folder.StartsWith(Path.GetDirectoryName(c.File) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (own && (Path.GetFileName(c.File).Equals(starter, StringComparison.OrdinalIgnoreCase)
                        || c.Arguments.Contains(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))) return c;
        }
        return null;
    }

    private static List<(string File, string Arguments)> StartCommands()
    {
        if (TestList is not null) return [.. TestLines("run ").Select(Split).OfType<(string, string)>()];
        var commands = new List<(string, string)>();
        foreach (var (root, key) in new[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        })
        {
            try
            {
                using var run = root.OpenSubKey(key);
                foreach (var name in run?.GetValueNames() ?? [])
                    if (run!.GetValue(name) is string text && Split(text) is { } command && File.Exists(command.File)) commands.Add(command);
            }
            catch (Exception e) when (Unreadable(e)) { }
        }
        return commands;
    }

    /// <summary>A command as its program and the rest. Many are written without quotes around a path with spaces in it.</summary>
    internal static (string File, string Arguments)? Split(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        int end;
        if (command.StartsWith('"'))
        {
            end = command.IndexOf('"', 1);
            return end < 2 ? null : (Slashes(command[1..end]), command[(end + 1)..].Trim());
        }
        end = -1;
        while ((end = command.IndexOf(".exe", end + 1, StringComparison.OrdinalIgnoreCase)) >= 0) // not one inside a folder's name
            if (end + 4 == command.Length || command[end + 4] == ' ') return (Slashes(command[..(end + 4)]), command[(end + 4)..].Trim());
        return null;

        static string Slashes(string path) => path.Replace('/', '\\');
    }

    private static readonly string[] QuietWords = ["tray", "minimi", "silent", "background", "hidden", "autostart", "auto-start", "startup", "autorun"];

    /// <summary>The arguments a running program was started with, when they say it opened without its window. Null otherwise:
    /// the same ones would open it in front of everything.</summary>
    public static string? QuietArguments(int pid)
    {
        if (Native.CommandLine(pid) is not { } line || Split(line) is not { } command) return null;
        // Windows started it for one of its own reasons (a notification). It isn't there for this one.
        var arguments = string.Join(' ', command.Arguments.Split(' ').Where(a => !a.Equals("-Embedding", StringComparison.OrdinalIgnoreCase)));
        return QuietWords.Any(w => arguments.Contains(w, StringComparison.OrdinalIgnoreCase)) ? arguments : null;
    }
}
