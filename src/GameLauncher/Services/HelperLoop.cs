using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// The main loop of the helpers with nothing on screen (Turbo's guard and services helper, the notifications' guard): a check
/// every couple of seconds, and a hidden window so Windows tells them when the user shuts down, restarts or signs
/// out. A program without a window is simply ended then, with no chance to put anything back.
/// </summary>
internal static unsafe partial class HelperLoop
{
    private static Action? _shuttingDown;

    /// <summary>Runs <paramref name="check"/> every <paramref name="everyMs"/> until it returns false.
    /// <paramref name="shuttingDown"/> runs instead when Windows ends the session; it has a few seconds.</summary>
    public static void Run(int everyMs, Func<bool> check, Action shuttingDown)
    {
        _shuttingDown = shuttingDown;
        CreateHiddenWindow();
        var message = stackalloc byte[64]; // MSG
        var last = Stopwatch.GetTimestamp();
        while (true)
        {
            var wait = everyMs - (int)Stopwatch.GetElapsedTime(last).TotalMilliseconds;
            if (wait > 0) MsgWaitForMultipleObjectsEx(0, 0, (uint)wait, 0x04FF /* QS_ALLINPUT */, 4 /* MWMO_INPUTAVAILABLE */);
            while (PeekMessageW(message, 0, 0, 0, 1 /* PM_REMOVE */)) DispatchMessageW(message);
            if (_shuttingDown is null) return; // everything is back already
            if (Stopwatch.GetElapsedTime(last).TotalMilliseconds < everyMs) continue;
            last = Stopwatch.GetTimestamp();
            if (!check()) return;
        }
    }

    private static void CreateHiddenWindow()
    {
        fixed (char* name = "SaladLauncherTurboHelper")
        {
            var c = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                Procedure = &WindowProc,
                Instance = GetModuleHandleW(0),
                ClassName = name,
            };
            RegisterClassExW(&c);
            // A normal top level window that is never shown: message only windows aren't told about shutting down.
            CreateWindowExW(0x80 /* WS_EX_TOOLWINDOW */, name, name, 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, c.Instance, 0);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case 0x0011: // WM_QUERYENDSESSION: never in the way of shutting down
                return 1;
            case 0x0016 when wParam != 0: // WM_ENDSESSION, and it really ends (0: the user cancelled)
                var action = _shuttingDown;
                _shuttingDown = null;
                try { action?.Invoke(); } // now: Windows may end this program as soon as this returns
                catch (Exception e) { Turbo.Log($"helper: shutting down failed: {e.Message}"); }
                return 0;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass // WNDCLASSEXW
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* MenuName, ClassName;
        public nint SmallIcon;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* title, uint style, int x, int y, int width, int height,
                                                nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint ms, uint wakeMask, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(void* message, nint window, uint min, uint max, uint remove);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(void* message);
}
