using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using Windows.ApplicationModel;

namespace GameLauncher.Services;

/// <summary>
/// Apps from the Microsoft Store, for Turbo. Their files are in a folder with the version in its name that is Windows' own:
/// they are started by their id instead, and every update moves them. So settings know them by that id, written the way
/// Windows opens one (shell:AppsFolder\Example.App_1234567890abc!App).
/// </summary>
internal static unsafe partial class StoreApps
{
    private const string Prefix = @"shell:AppsFolder\";
    private const string Folder = @"\WindowsApps\";

    public static bool IsId(string app) => app.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsStoreApp(string path) => path.Contains(Folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>The id of a running Store app, or null. Any program that one starts carries its id as well, so the file has to
    /// be one of the Store's.</summary>
    public static string? IdOf(int pid, string path) => IsStoreApp(path) && Native.AppId(pid) is { } id ? Prefix + id : null;

    /// <summary>What Windows knows about it, or null when it isn't installed any more.</summary>
    public static AppInfo? Find(string id)
    {
        try { return AppInfo.GetFromAppUserModelId(id[Prefix.Length..]); }
        catch (Exception) { return null; }
    }

    public static string? NameOf(string id)
    {
        try { return Find(id)?.DisplayInfo.DisplayName is { Length: > 0 } name ? name : null; }
        catch (Exception) { return null; }
    }

    /// <summary>A path without the version in it, so that an app that was updated while a game ran is still the same one:
    /// Example.App_1.2.3.0_x64__1234567890abc becomes Example.App_1234567890abc.</summary>
    public static string Unversioned(string path)
    {
        var at = path.IndexOf(Folder, StringComparison.OrdinalIgnoreCase) + Folder.Length;
        if (at < Folder.Length || path.IndexOf('\\', at) is var end && end < 0) return path;
        var parts = path[at..end].Split('_');
        return parts.Length < 5 ? path : $"{path[..at]}{parts[0]}_{parts[^1]}{path[end..]}";
    }

    /// <summary>What Windows starts the app with at sign in, when its maker gave it arguments for that (Claude's --startup), or
    /// null. A package can hold several apps: only this one's.</summary>
    public static string? SignInArguments(string id)
    {
        try
        {
            if (Find(id)?.Package.InstalledPath is not { Length: > 0 } folder) return null;
            var app = XDocument.Load(Path.Combine(folder, "AppxManifest.xml")).Descendants()
                               .FirstOrDefault(e => e.Name.LocalName == "Application" && (string?)e.Attribute("Id") == id[(id.IndexOf('!') + 1)..]);
            return app?.Descendants().Where(e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == "windows.startupTask"
                                                 && ((string?)e.Attribute("Executable") ?? "").Equals((string?)app.Attribute("Executable"), StringComparison.OrdinalIgnoreCase))
                       .SelectMany(e => e.Attributes()).FirstOrDefault(a => a.Name.LocalName == "Parameters")?.Value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or COMException) { return null; }
    }

    // ---------- Starting one ----------

    private static readonly Guid Class = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");     // ApplicationActivationManager
    private static readonly Guid Interface = new("2e941141-7f97-4756-ba1d-9decde894a3d"); // IApplicationActivationManager

    /// <summary>Starts one the way the Start menu does, with arguments. Zero or above when it worked.</summary>
    public static int Start(string id, string arguments)
    {
        var started = CoInitializeEx(0, 0 /* multithreaded */); // no matter if the thread is something else already
        try
        {
            var result = CoCreateInstance(Class, 0, 1 /* CLSCTX_INPROC_SERVER */, Interface, out var manager);
            if (result < 0) return result;
            try
            {
                int pid;
                fixed (char* app = id[Prefix.Length..])
                fixed (char* args = arguments)
                    return ((delegate* unmanaged[Stdcall]<nint, char*, char*, uint, int*, int>)(*(void***)manager)[3])(manager, app, args, 2 /* AO_NOERRORUI */, &pid);
            }
            finally { Marshal.Release(manager); }
        }
        finally { if (started >= 0) CoUninitialize(); }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint kind);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid face, out nint made);
}

/// <summary>Whether two paths are the same program, also when a Store app was updated in between.</summary>
internal sealed class SameProgram : IEqualityComparer<string>
{
    public static readonly SameProgram Comparer = new();

    public static bool Is(string a, string b) => Comparer.Equals(a, b);

    public bool Equals(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || (a is not null && b is not null && string.Equals(StoreApps.Unversioned(a), StoreApps.Unversioned(b), StringComparison.OrdinalIgnoreCase));

    public int GetHashCode(string path) => StringComparer.OrdinalIgnoreCase.GetHashCode(StoreApps.Unversioned(path));
}
