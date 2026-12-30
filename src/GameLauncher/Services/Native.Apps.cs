using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>What closing programs that have no window takes, and keeping their windows out of the way when they come back
/// (Turbo.Closing.cs).</summary>
internal static unsafe partial class Native
{
    private const uint ProcessTerminate = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong Reads, Writes, Others, Read, Written, Other; }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessIoCounters(nint process, out IoCounters counters);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint code);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(nint process, int kind, void* information, uint size, out uint needed);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint ms, out nint answer);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint window, int how);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("kernel32.dll")]
    private static partial int GetApplicationUserModelId(nint process, ref uint length, char* id);

    /// <summary>The id a Store app runs under, or null for any other program.</summary>
    public static string? AppId(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0) return null;
        try
        {
            var length = 200u; // 130 at most, with the zero at the end
            var id = stackalloc char[(int)length];
            return GetApplicationUserModelId(handle, ref length, id) == 0 ? new string(id) : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>What a program has written and sent or received so far, in bytes. Null when Windows won't say.</summary>
    public static ulong? Moved(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0) return null;
        try { return GetProcessIoCounters(handle, out var io) ? io.Written + io.Other : null; }
        finally { CloseHandle(handle); }
    }

    /// <summary>Whether Windows lets this launcher end a program. Not one that runs as administrator, or that guards itself.</summary>
    public static bool MayEnd(int pid)
    {
        var handle = OpenProcess(ProcessTerminate, false, pid);
        if (handle != 0) CloseHandle(handle);
        return handle != 0;
    }

    /// <summary>Ends a program, unless its id belongs to another one by now.</summary>
    public static bool EndProgram(int pid, string path)
    {
        var handle = OpenProcess(ProcessTerminate, false, pid);
        if (handle == 0) return false;
        try { return string.Equals(ProcessPath(pid), path, StringComparison.OrdinalIgnoreCase) && TerminateProcess(handle, 0); }
        finally { CloseHandle(handle); }
    }

    /// <summary>The command a program was started with, or null.</summary>
    public static string? CommandLine(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0) return null;
        try
        {
            const int CommandLineInformation = 60; // a UNICODE_STRING with the text behind it
            _ = NtQueryInformationProcess(handle, CommandLineInformation, null, 0, out var size);
            if (size is 0 or > 200_000) return null;
            var buffer = new byte[size];
            fixed (byte* p = buffer)
            {
                if (NtQueryInformationProcess(handle, CommandLineInformation, p, size, out _) != 0) return null;
                var length = *(ushort*)p / sizeof(char);
                var text = *(char**)(p + sizeof(nint));
                return text == null ? null : new string(text, 0, length);
            }
        }
        finally { CloseHandle(handle); }
    }

    [ThreadStatic] private static List<(nint, int)>? _all;

    /// <summary>Every top level window, also the hidden ones, with the process that owns it.</summary>
    public static List<(nint Window, int Pid)> AllWindows()
    {
        _all = [];
        EnumWindows(&OnAnyWindow, 0);
        var all = _all;
        _all = null;
        return all;
    }

    [UnmanagedCallersOnly]
    private static int OnAnyWindow(nint window, nint param)
    {
        GetWindowThreadProcessId(window, out var pid);
        _all?.Add((window, pid));
        return 1;
    }

    /// <summary>
    /// Asks programs to save what they have and quit, the way Windows does before an installer replaces them (Restart
    /// Manager) and when the PC shuts down. Programs without a window hear it too, through their hidden ones.
    /// </summary>
    public static void AskToQuit(IReadOnlyCollection<int> pids)
    {
        const uint QueryEndSession = 0x0011, EndSession = 0x0016, AbortIfHung = 2;
        const nint CloseApp = 1; // ENDSESSION_CLOSEAPP: only this program, Windows itself stays
        var windows = AllWindows().Where(w => pids.Contains(w.Pid)).GroupBy(w => w.Pid).ToList();
        Parallel.ForEach(windows, program =>
        {
            foreach (var (window, _) in program)
                if (SendMessageTimeout(window, QueryEndSession, 0, CloseApp, AbortIfHung, 1000, out var agrees) != 0 && agrees == 0) return; // not now
            foreach (var (window, _) in program)
                SendMessageTimeout(window, EndSession, 1, CloseApp, AbortIfHung, 1000, out _);
        });
    }

    /// <summary>Puts a window in the taskbar without giving any other one the front.</summary>
    public static void PutAway(nint window) => ShowWindowAsync(window, 7 /* SW_SHOWMINNOACTIVE */);

    public static bool IsPutAway(nint window) => IsIconic(window);

    /// <summary>Keeps a window above the others, or not any more. Nothing else about it changes.</summary>
    public static void OnTop(nint window, bool on)
    {
        if ((GetWindowLongPtrW(window, GwlExStyle) & 8 /* WS_EX_TOPMOST */) != 0 == on) return; // raised again, it would cover the volume
        SetWindowPos(window, on ? -1 : -2 /* HWND_TOPMOST, HWND_NOTOPMOST */, 0, 0, 0, 0, 0x13 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */);
    }

    /// <summary>Puts a window that was kept above the others behind the one that has the front now. Only not being on top any
    /// more would leave it over that one.</summary>
    public static void GiveWay(nint window)
    {
        var front = InFront();
        if (front != 0 && front != window) SetWindowPos(window, front, 0, 0, 0, 0, 0x13);
        OnTop(window, false); // for a front window that is always on top itself
    }
}
