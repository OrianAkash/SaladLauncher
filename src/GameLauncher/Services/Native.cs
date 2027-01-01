using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>The few Windows calls Turbo needs: process paths, windows, power plans and services. Plus the taskbar id
/// for the installed launcher (Updater).</summary>
internal static unsafe partial class Native
{
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandle(nint name);

    [LibraryImport("user32.dll", EntryPoint = "LoadImageW")]
    private static partial nint LoadImage(nint instance, nint name, uint type, int width, int height, uint flags);

    /// <summary>The exe's own icon (the compiler stores ApplicationIcon as resource 32512), shared, so never freed.</summary>
    internal static nint AppIcon() => LoadImage(GetModuleHandle(0), 32512, 1 /* IMAGE_ICON */, 0, 0, 0x8040 /* LR_SHARED | LR_DEFAULTSIZE */);

    private static readonly Dictionary<int, nint> SizedIcons = [];

    /// <summary>The same icon at one size, for the tray. Not shared: Windows hands every shared size the first one loaded.</summary>
    internal static nint AppIcon(int size)
    {
        if (!SizedIcons.TryGetValue(size, out var icon))
            SizedIcons[size] = icon = LoadImage(GetModuleHandle(0), 32512, 1 /* IMAGE_ICON */, size, size, 0);
        return icon;
    }

    // ---------- Processes ----------

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref uint size);

    /// <summary>The program file a process runs, or null (gone, or a protected system process).</summary>
    public static string? ProcessPath(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == 0) return null;
        try
        {
            var buffer = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32EnumProcesses", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumProcesses(int* ids, uint bytes, out uint bytesReturned);

    /// <summary>Every process with its program file, where Windows tells us. Process ids only, from one call:
    /// Turbo asks every two seconds while a game runs, and the full process list (every thread of every
    /// process) would cost far more than the answer.</summary>
    public static List<(int Pid, string Path)> ProcessPaths()
    {
        var ids = ProcessIds();
        var list = new List<(int, string)>(ids.Length);
        foreach (var id in ids)
            if (ProcessPath(id) is { } path) list.Add((id, path));
        return list;
    }

    /// <summary>The id of every process, without Windows' own first two (0 and 4).</summary>
    public static int[] ProcessIds()
    {
        var ids = new int[1024];
        uint bytes;
        while (true)
        {
            fixed (int* p = ids)
                if (!EnumProcesses(p, (uint)(ids.Length * sizeof(int)), out bytes)) return [];
            if (bytes < ids.Length * sizeof(int)) break; // all of them fit
            ids = new int[ids.Length * 2];
        }
        return ids.Take((int)(bytes / sizeof(int))).Where(id => id > 4).ToArray();
    }

    /// <summary>When a process started, or null when it is gone or Windows won't say.</summary>
    public static DateTime? ProcessStart(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Something to wait on that is set once the process ends, or null when Windows doesn't allow that for this one.</summary>
    public static WaitHandle? EndOf(int pid) =>
        OpenProcess(0x00100000 /* SYNCHRONIZE */, false, pid) is var handle and not 0 ? new ProcessEnd(handle) : null;

    private sealed partial class ProcessEnd : WaitHandle
    {
        public ProcessEnd(nint process) => SafeWaitHandle = new(process, ownsHandle: true);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryUnbiasedInterruptTime(out ulong time);

    /// <summary>How long the PC has been running, in ticks (10 million a second), without the time it slept.</summary>
    public static ulong AwakeTime() => QueryUnbiasedInterruptTime(out var time) ? time : 0;

    // ---------- Windows (the ones in Alt+Tab) ----------

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint window);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int pid);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    private const uint GwOwner = 4, DwmCloaked = 14, WmClose = 0x0010;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;

    [ThreadStatic] private static List<(nint, int)>? _found;

    /// <summary>Top level windows a person would see in Alt+Tab, with the process that owns each.</summary>
    public static List<(nint Window, int Pid)> AppWindows()
    {
        _found = [];
        EnumWindows(&OnWindow, 0);
        var found = _found;
        _found = null;
        return found;
    }

    [UnmanagedCallersOnly]
    private static int OnWindow(nint window, nint param)
    {
        if (!IsWindowVisible(window) || GetWindow(window, GwOwner) != 0 || GetWindowTextLengthW(window) == 0) return 1;
        if ((GetWindowLongPtrW(window, GwlExStyle) & WsExToolWindow) != 0) return 1;
        if (DwmGetWindowAttribute(window, DwmCloaked, out var cloaked, 4) == 0 && cloaked != 0) return 1; // hidden Store app frames
        GetWindowThreadProcessId(window, out var pid);
        _found?.Add((window, pid));
        return 1;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint attach, uint to, [MarshalAs(UnmanagedType.Bool)] bool on);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BringWindowToTop(nint window);

    /// <summary>Brings the launcher back to the front when a game closes (console mode). Windows only lets the
    /// app in front give the front away, so for that moment the launcher shares its input queue with it.</summary>
    public static void BringToFront(nint window)
    {
        var front = InFront();
        if (front == window) return;
        if (TestFront) Given(window);
        var theirs = front == 0 ? 0 : GetWindowThreadProcessId(front, out _);
        var mine = GetCurrentThreadId();
        var attached = theirs != 0 && theirs != mine && AttachThreadInput(mine, theirs, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally { if (attached) AttachThreadInput(mine, theirs, false); }
    }

    public static bool IsInFront(nint window) => InFront() == window;

    /// <summary>Another window than this one has the front. Not when nobody has it, as for a moment while it changes hands.</summary>
    public static bool IsOtherInFront(nint window) => InFront() is var front && front != 0 && front != window;

    /// <summary>The window in front, 0 if there is none.</summary>
    public static nint InFront() => TestFront ? FrontByOrder(out _) : GetForegroundWindow();

    /// <summary>Gives the front to another window. Only works while this program has it.</summary>
    public static void GiveFront(nint window)
    {
        if (TestFront) Given(window);
        SetForegroundWindow(window);
    }

    // Tests run on a Windows desktop nobody sees, and Windows only ever has a window in front on the one that is seen. With
    // GAMELAUNCHER_TESTFRONT=1 the order of the windows stands in for it: a window that opens or is brought up has the front,
    // also behind a launcher that is always on top, until the launcher hands it on.

    public static readonly bool TestFront = Environment.GetEnvironmentVariable("GAMELAUNCHER_TESTFRONT") == "1";
    private static (nint To, nint Over) _given;

    private static void Given(nint window)
    {
        FrontByOrder(out var over);
        _given = (window, over);
    }

    private static nint FrontByOrder(out nint other)
    {
        nint mine = 0;
        other = 0;
        for (var w = GetWindow(GetDesktopWindow(), 5 /* GW_CHILD: the topmost */); w != 0 && other == 0; w = GetWindow(w, 2 /* GW_HWNDNEXT */))
        {
            var style = GetWindowLongPtrW(w, GwlExStyle);
            if (!IsWindowVisible(w) || GetWindow(w, GwOwner) != 0 || (style & (WsExToolWindow | 0x8000000 /* WS_EX_NOACTIVATE */)) != 0) continue;
            if (!GetClientRect(w, out var area) || area.Right < 40 || area.Bottom < 40) continue;
            GetWindowThreadProcessId(w, out var pid);
            if (pid != Environment.ProcessId) other = w;
            else if ((style & 8 /* WS_EX_TOPMOST */) == 0) return w;
            else mine = w;
        }
        return _given.To != 0 && _given.Over == other && IsWindowVisible(_given.To) ? _given.To : other != 0 ? other : mine;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetDesktopWindow();

    // ---------- What is drawn in the launcher's window ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowEx(nint parent, nint after, string kind, string? title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect area);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    /// <summary>WinUI draws into a window inside the launcher's. Made a sixteenth as wide and as high (the same shape, so
    /// the page is laid out the same), it needs next to nothing of the graphics card's memory. Around it the launcher's
    /// window is black. WinUI sizes it itself whenever the launcher's window changes.</summary>
    public static void DrawSmall(nint window, bool on)
    {
        var inside = FindWindowEx(window, 0, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
        if (inside == 0 || !GetClientRect(window, out var area) || area.Right < 16 || area.Bottom < 16) return;
        var by = on ? 16 : 1;
        SetWindowPos(inside, 0, 0, 0, area.Right / by, area.Bottom / by, 0x16 /* SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE */);
    }

    // ---------- Quick launch's window ----------

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint size);

    /// <summary>Rounded corners (Windows 11) on a window without a title bar, which would be square.</summary>
    public static void RoundCorners(nint window) => DwmSetWindowAttribute(window, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, 2 /* DWMWCP_ROUND */, 4);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLong(nint window, int index, nint value);

    /// <summary>Closes the menu that is open on this thread, if there is one.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EndMenu();

    /// <summary>Keeps a window out of the taskbar and Alt+Tab. AppWindow.IsShownInSwitchers asks Explorer to do it, which
    /// throws while the taskbar isn't there yet, such as when the launcher starts with Windows.</summary>
    public static void KeepOutOfTaskbar(nint window) =>
        SetWindowLong(window, -20 /* GWL_EXSTYLE */, (GetWindowLong(window, -20) | 0x80 /* WS_EX_TOOLWINDOW */) & ~(nint)0x40000 /* WS_EX_APPWINDOW */);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out ScreenPoint point);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(ScreenPoint point, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    /// <summary>Where the mouse is, in screen pixels, and the scaling of the screen it is on (1 at 100%).</summary>
    public static (int X, int Y, double Scale) Cursor()
    {
        GetCursorPos(out var at);
        var scale = GetDpiForMonitor(MonitorFromPoint(at, 2 /* nearest */), 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        return (at.X, at.Y, scale);
    }

    /// <summary>The process that owns the window in front, 0 if there is none.</summary>
    public static int FrontProcess()
    {
        var front = InFront();
        if (front == 0) return 0;
        GetWindowThreadProcessId(front, out var pid);
        return pid;
    }

    /// <summary>Asks a window to close, exactly like clicking its X: the app can still ask to save.</summary>
    public static void AskToClose(nint window) => PostMessage(window, WmClose, 0, 0);

    // ---------- Power plans ----------

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(nint root, out Guid* scheme);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveScheme(nint root, Guid* scheme);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerEnumerate(nint root, nint scheme, nint subGroup, uint accessFlags, uint index, Guid* buffer, ref uint size);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    public static Guid? ActivePowerPlan()
    {
        if (PowerGetActiveScheme(0, out var scheme) != 0 || scheme == null) return null;
        var guid = *scheme;
        LocalFree((nint)scheme);
        return guid;
    }

    public static bool SetPowerPlan(Guid plan) => PowerSetActiveScheme(0, &plan) == 0;

    public static List<Guid> PowerPlans()
    {
        const uint AccessScheme = 16;
        var plans = new List<Guid>();
        for (uint i = 0; i < 64; i++)
        {
            Guid g;
            uint size = (uint)sizeof(Guid);
            if (PowerEnumerate(0, 0, 0, AccessScheme, i, &g, ref size) != 0) break;
            plans.Add(g);
        }
        return plans;
    }

    // ---------- Services ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManager(string? machine, string? database, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint manager, string name, uint access);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatus(nint service, out ServiceStatus status);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ControlService(nint service, uint control, out ServiceStatus status);

    [LibraryImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartService(nint service, uint argCount, nint args);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);

    private const uint ScManagerConnect = 1, ServiceQueryStatus = 4, ServiceStart = 0x10, ServiceStop = 0x20;
    private const uint StateStopped = 1, StateStopPending = 3, StateRunning = 4, ControlStop = 1;

    /// <summary>Whether a service is running. Anyone may ask; no admin rights needed.</summary>
    public static bool IsServiceRunning(string name) => WithService(name, ServiceQueryStatus,
        s => QueryServiceStatus(s, out var st) && st.CurrentState == StateRunning);

    /// <summary>Stops a running service and waits for it (admin only). False if Windows refused. True even if it is
    /// still busy stopping after the wait: it will stop, so it has to be started again later all the same.</summary>
    public static bool StopService(string name) => WithService(name, ServiceQueryStatus | ServiceStop, s =>
    {
        if (!ControlService(s, ControlStop, out _)) return false; // e.g. another running service needs it
        WaitFor(s, StateStopped);
        return true;
    });

    /// <summary>Starts a service again (admin only). One that is still stopping is waited for first, unless
    /// <paramref name="wait"/> is off: then it is only asked to start.</summary>
    public static bool StartServiceAgain(string name, bool wait = true) => WithService(name, ServiceQueryStatus | ServiceStart, s =>
    {
        if (wait && QueryServiceStatus(s, out var now) && now.CurrentState == StateStopPending) WaitFor(s, StateStopped);
        var asked = StartService(s, 0, 0);
        return wait ? WaitFor(s, StateRunning) : asked;
    });

    private static bool WaitFor(nint service, uint state)
    {
        for (var i = 0; i < 60; i++) // up to 15 s
        {
            if (QueryServiceStatus(service, out var st) && st.CurrentState == state) return true;
            Thread.Sleep(250);
        }
        return false;
    }

    private static bool WithService(string name, uint access, Func<nint, bool> action)
    {
        var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == 0) return false;
        try
        {
            var service = OpenService(manager, name, access);
            if (service == 0) return false;
            try { return action(service); }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
}
