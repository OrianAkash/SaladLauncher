using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// What Windows knows about whether anybody is there, for console mode's idle screen and "Sleep when idle"
/// (ConsoleView.Idle.cs): when the keyboard or mouse was last touched, whether some program wants the PC to stay awake, and
/// whether it has slept meanwhile. Each is one quick call, asked only when a wait is over.
/// </summary>
internal static unsafe partial class PcAwake
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size, Tick;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(LastInput* info);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryUnbiasedInterruptTime(out ulong time);

    [LibraryImport("powrprof.dll")]
    private static partial int CallNtPowerInformation(int level, void* input, uint inputSize, void* output, uint outputSize);

    /// <summary>How long nobody has touched the keyboard or the mouse, in any program, in milliseconds. A controller doesn't
    /// count for Windows: that is ours to know.</summary>
    public static long Untouched
    {
        get
        {
            var info = new LastInput { Size = (uint)sizeof(LastInput) };
            return GetLastInputInfo(&info) ? (uint)Environment.TickCount64 - info.Tick : 0;
        }
    }

    private static long _told = long.MinValue / 2;

    /// <summary>Somebody pressed a button on the controller. Windows doesn't count that as using the PC, so without a word the
    /// screen would go dark on somebody who only browses with it. This is as if the mouse had been moved: it starts Windows'
    /// own waits again, once, and holds nothing.</summary>
    public static void InUse()
    {
        var now = Environment.TickCount64;
        if (now - _told < 5000) return;
        _told = now;
        SetThreadExecutionState(1 | 2); // ES_SYSTEM_REQUIRED, ES_DISPLAY_REQUIRED, without ES_CONTINUOUS
    }

    /// <summary>Some program keeps the PC awake now: one that plays sound or shows a film, or asked for it (a download). Also
    /// true while console mode's own music plays, so that has to be off to tell.</summary>
    public static bool Wanted
    {
        get
        {
            uint state = 0;
            return CallNtPowerInformation(16 /* SystemExecutionState */, null, 0, &state, sizeof(uint)) == 0 && (state & 3) != 0;
        }
    }

    private static long _asleep = Asleep;

    /// <summary>How long the PC has slept since it was started, in milliseconds.</summary>
    private static long Asleep => QueryUnbiasedInterruptTime(out var awake) ? Environment.TickCount64 - (long)(awake / 10_000) : 0;

    /// <summary>Whether the PC has slept since this was last asked: waits that ran through that don't count.</summary>
    public static bool Slept()
    {
        var before = _asleep;
        _asleep = Asleep;
        return _asleep - before > 2000;
    }
}
