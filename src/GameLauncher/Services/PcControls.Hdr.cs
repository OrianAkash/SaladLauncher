using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// HDR on the screen a window is on, the same switch as in Windows' display settings. Windows 11 24H2 tells HDR and wide
/// color apart and has a switch of its own for each; before it, one switch stood for both. The newer one is asked first.
/// </summary>
internal static unsafe partial class PcControls
{
    /// <param name="On">The screen shows HDR now.</param>
    /// <param name="Held">Windows keeps it off for now (on battery, or by a rule on the PC): the switch does nothing.</param>
    public readonly record struct HdrState(bool On, bool Held);

    /// <summary>Tests (dry run): what the switch was pressed to; nothing is sent to Windows.</summary>
    private static bool? _pretendHdr;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPath
    {
        public Luid SourceAdapter;
        public uint SourceId, SourceMode, SourceStatus;
        public Luid TargetAdapter;
        public uint TargetId, TargetMode, Technology, Rotation, Scaling, RefreshTop, RefreshBottom, ScanLines;
        public int Available;
        public uint TargetStatus, Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DisplayMode;

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayHeader(uint type, int size, Luid adapter, uint id)
    {
        public uint Type = type;
        public int Size = size;
        public Luid Adapter = adapter;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceName
    {
        public DisplayHeader Header;
        public fixed char Device[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo
    {
        public DisplayHeader Header;
        public uint Flags, Encoding, Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo2
    {
        public DisplayHeader Header;
        public uint Flags, Encoding, Bits, Active; // 0: plain, 1: wide color, 2: HDR
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorSwitch
    {
        public DisplayHeader Header;
        public uint On;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenInfo
    {
        public int Size;
        public fixed int Areas[8];
        public uint Flags;
        public fixed char Device[32];
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, uint* paths, uint* modes);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(uint flags, uint* pathCount, DisplayPath* paths, uint* modeCount, DisplayMode* modes, nint topology);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(void* packet);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigSetDeviceInfo(void* packet);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static partial int GetMonitorInfo(nint monitor, ScreenInfo* info);

    /// <summary>HDR on the screen this window is on; null when that screen can't show it.</summary>
    public static HdrState? Hdr(nint window)
    {
        if (DryRun && _pretendHdr is { } pretend) return new HdrState(pretend, false);
        return Screen(window) is { } screen ? Hdr(screen) : null;
    }

    /// <summary>Switches it, waits until the screen is through (it goes dark for a moment), and says what Windows says it is
    /// then. Takes a second or two: not on the window's thread.</summary>
    public static HdrState? SetHdr(nint window, bool on)
    {
        if (DryRun)
        {
            _pretendHdr = on;
            App.Note($"hdr: {(on ? "on" : "off")} (dry run, nothing done)");
            return Hdr(window);
        }
        if (Screen(window) is not { } screen) return null;
        var packet = new ColorSwitch { Header = new(16 /* SET_HDR_STATE */, sizeof(ColorSwitch), screen.TargetAdapter, screen.TargetId), On = on ? 1u : 0 };
        var result = DisplayConfigSetDeviceInfo(&packet);
        if (result != 0)
        {
            packet.Header.Type = 10; // SET_ADVANCED_COLOR_STATE, before 24H2
            result = DisplayConfigSetDeviceInfo(&packet);
        }
        // The answer comes before the screen is through.
        var now = Hdr(window);
        for (var i = 0; result == 0 && i < 30 && now?.On != on; i++)
        {
            Thread.Sleep(100);
            now = Hdr(window);
        }
        App.Note($"hdr: asked for {(on ? "on" : "off")}, now {(now is { } s ? s.On ? "on" : "off" : "not there")}{(result == 0 ? "" : $" (error {result})")}");
        return now;
    }

    private static HdrState? Hdr(DisplayPath screen)
    {
        var info = new ColorInfo2 { Header = new(15 /* GET_ADVANCED_COLOR_INFO_2 */, sizeof(ColorInfo2), screen.TargetAdapter, screen.TargetId) };
        if (DisplayConfigGetDeviceInfo(&info) == 0)
            return (info.Flags & 0x10 /* HDR supported */) == 0 ? null
                : new HdrState(info.Active == 2, info.Active != 2 && (info.Flags & 0x08 /* limited by a rule */) != 0);
        var old = new ColorInfo { Header = new(9 /* GET_ADVANCED_COLOR_INFO */, sizeof(ColorInfo), screen.TargetAdapter, screen.TargetId) };
        // Supported, and not only wide color (which looks the same here on a screen without HDR).
        if (DisplayConfigGetDeviceInfo(&old) != 0 || (old.Flags & 0x01) == 0 || (old.Flags & 0x04) != 0) return null;
        return new HdrState((old.Flags & 0x02) != 0, (old.Flags & 0x08) != 0);
    }

    /// <summary>The way from the graphics card to the screen the window is on.</summary>
    private static DisplayPath? Screen(nint window)
    {
        var monitor = new ScreenInfo { Size = sizeof(ScreenInfo) };
        if (GetMonitorInfo(MonitorFromWindow(window, 2 /* nearest */), &monitor) == 0) return null;
        var device = new string(monitor.Device);

        const uint activeOnly = 2;
        for (var i = 0; i < 3; i++) // a screen that comes or goes in between makes the lists too short
        {
            uint pathCount, modeCount;
            if (GetDisplayConfigBufferSizes(activeOnly, &pathCount, &modeCount) != 0 || pathCount == 0) return null;
            var paths = new DisplayPath[pathCount];
            var modes = new DisplayMode[modeCount];
            fixed (DisplayPath* p = paths)
            fixed (DisplayMode* m = modes)
            {
                var result = QueryDisplayConfig(activeOnly, &pathCount, p, &modeCount, m, 0);
                if (result == 122 /* too short */) continue;
                if (result != 0) return null;
            }
            foreach (var path in paths.AsSpan(0, (int)pathCount))
            {
                var name = new SourceName { Header = new(1 /* GET_SOURCE_NAME */, sizeof(SourceName), path.SourceAdapter, path.SourceId) };
                if (DisplayConfigGetDeviceInfo(&name) == 0 && new string(name.Device) == device) return path;
            }
            return null;
        }
        return null;
    }
}
