using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// One launcher at a time. The launcher can be in the tray with no window to see, so starting it again (the Start
/// menu, a shortcut) brings that one up instead of starting a second one that would fight it over the shortcut and
/// the library. Goes by the program's own path: a copy in another folder (a build being tried out) is a launcher
/// of its own.
/// </summary>
internal static partial class OneCopy
{
    /// <summary>Names the lock, and the hidden window (Tray) a second start talks to.</summary>
    public static readonly string Name = $"SaladLauncher-{Hash((Environment.ProcessPath ?? "").ToLowerInvariant()):x8}";

    /// <summary>What a second start asks of the launcher that is already running (Tray.StartedAgain).</summary>
    public enum Ask { Open, Console, Nothing }

    private static Mutex? _lock; // held until the process ends

    /// <summary>True when a launcher is already running and has been asked to come up: this one should exit.</summary>
    public static bool HandOver(string[] args)
    {
        try
        {
            _lock = new Mutex(false, @"Local\" + Name);
            // The other one may still be starting (no window yet) or just closing (gone in a moment).
            for (var i = 0; i < 100; i++)
            {
                try
                {
                    if (_lock.WaitOne(0)) return false;
                }
                catch (AbandonedMutexException) { return false; } // it ended without letting go: the lock is ours now
                var window = FindWindowW(Name, null);
                if (window != 0)
                {
                    var ask = args.Contains(PcControls.ConsoleArgument) ? Ask.Console
                            : args.Contains(PcControls.TrayArgument) ? Ask.Nothing : Ask.Open;
                    GetWindowThreadProcessId(window, out var pid);
                    AllowSetForegroundWindow(pid); // Windows let this start come to the front: pass that on
                    if (PostMessageW(window, Tray.StartedAgainMessage, (nint)ask, 0)) return true;
                }
                Thread.Sleep(50);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
        return false; // no answer in 5 seconds: better a second launcher than none
    }

    private static uint Hash(string text)
    {
        var h = 2166136261; // FNV-1a: the same in every run, unlike string.GetHashCode
        foreach (var c in text) h = (h ^ c) * 16777619;
        return h;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string className, string? title);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int pid);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int pid);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
