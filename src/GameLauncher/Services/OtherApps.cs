using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// Turbo's "slow down other apps": while a game runs, the apps that were already open give way to it, and get
/// their own speed back afterwards. Nothing is closed or paused, and the game itself is never touched (anti cheat
/// guards games against that; making everything else step back works just as well).
///
/// What changes for each app, all of it documented Windows settings that live only as long as the app runs:
/// - its priority goes to below normal, so when the CPU is full the game's threads go first,
/// - it runs in Windows' efficiency mode (EcoQoS), so its work leaves more of the CPU's power and heat to the game,
/// - its memory is the first Windows takes back if the game needs more than is free.
///
/// Only programs that were running before Turbo began are ever slowed, so a game can't be caught by mistake,
/// whatever starts it and wherever it is installed. Left alone: Windows itself, launchers and stores, voice chat,
/// music, input, VR, streaming, cooling, graphics drivers, security and anti cheat (<see cref="Turbo.KeepsItsSpeed"/>), and
/// any program that chose a high or a low priority of its own. The app in front always runs at its own speed, so
/// switching to a browser mid game feels the same as ever.
/// </summary>
public static unsafe partial class OtherApps
{
    /// <summary>The app's own values, noted before anything changes.</summary>
    private static bool Read(nint process, SlowedApp app)
    {
        app.Priority = GetPriorityClass(process);
        if (app.Priority is not (Normal or AboveNormal)) return false; // it chose to be out of the way, or first
        uint memory;
        if (!GetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint))) return false;
        app.Memory = memory;
        var throttle = new PowerThrottling { Version = 1 };
        if (GetProcessInformation(process, ProcessPowerThrottling, &throttle, (uint)sizeof(PowerThrottling)))
            (app.ThrottleControl, app.ThrottleState) = (throttle.ControlMask, throttle.StateMask);
        return true;
    }

    /// <summary>
    /// The programs to slow, with their own values: the user's own that were running before Turbo began, outside the
    /// games' folders, and not on Turbo's list of things that keep their speed. Changes nothing.
    /// </summary>
    public static List<SlowedApp> Find(DateTime began, IReadOnlyCollection<string> gameFolders, Func<string, bool>? only = null)
    {
        var folders = gameFolders.Select(f => f + Path.DirectorySeparatorChar).ToArray();
        ProcessIdToSessionId((uint)Environment.ProcessId, out var mine);
        var limit = began.ToFileTimeUtc();
        var found = new List<SlowedApp>();
        foreach (var (pid, path) in Native.ProcessPaths())
        {
            if (pid == Environment.ProcessId || !ProcessIdToSessionId((uint)pid, out var session) || session != mine) continue;
            if (Turbo.KeepsItsSpeed(path) || folders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase))) continue;
            if (only is not null && !only(path)) continue;
            var process = OpenProcess(SetInformation | QueryLimitedInformation, false, pid);
            if (process == 0) continue; // runs as admin, or guards itself: not ours to change
            try
            {
                var app = new SlowedApp { Pid = pid, Started = StartOf(process), Path = path };
                if (app.Started != 0 && app.Started < limit && Read(process, app)) found.Add(app);
            }
            finally { CloseHandle(process); }
        }
        return found;
    }

    /// <summary>Slows one app. False if it's gone by now.</summary>
    public static bool Slow(SlowedApp app) => With(app, process =>
    {
        SetPriorityClass(process, BelowNormal);
        Throttle(process, app.ThrottleControl | ExecutionSpeed, app.ThrottleState | ExecutionSpeed);
        var memory = MemoryLow;
        SetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint));
    });

    /// <summary>Gives one app its own values back, each only where it still has Turbo's: an app that changed its own
    /// meanwhile keeps what it chose.</summary>
    public static bool Restore(SlowedApp app) => With(app, process =>
    {
        if (GetPriorityClass(process) == BelowNormal) SetPriorityClass(process, app.Priority);
        var throttle = new PowerThrottling { Version = 1 };
        if (!GetProcessInformation(process, ProcessPowerThrottling, &throttle, (uint)sizeof(PowerThrottling))
            || (throttle.ControlMask == (app.ThrottleControl | ExecutionSpeed) && throttle.StateMask == (app.ThrottleState | ExecutionSpeed)))
            Throttle(process, app.ThrottleControl, app.ThrottleState);
        uint memory;
        if (GetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint)) && memory == MemoryLow)
        {
            memory = app.Memory;
            SetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint));
        }
    });

    /// <summary>
    /// Gives everything its speed back. A program started by a slowed one inherits its priority and memory priority,
    /// so programs that slowed apps started meanwhile are put back to normal as well.
    /// </summary>
    public static int RestoreAll(IReadOnlyCollection<SlowedApp> apps)
    {
        if (apps.Count == 0) return 0;
        var restored = apps.Count(Restore);
        var known = apps.Select(a => a.Pid).ToHashSet();
        var paths = apps.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parents = Parents();
        foreach (var (pid, path) in Native.ProcessPaths())
        {
            if (known.Contains(pid) || !(paths.Contains(path) || parents.TryGetValue(pid, out var parent) && known.Contains(parent))) continue;
            var process = OpenProcess(SetInformation | QueryLimitedInformation, false, pid);
            if (process == 0) continue;
            if (GetPriorityClass(process) == BelowNormal) SetPriorityClass(process, Normal);
            uint memory;
            if (GetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint)) && memory == MemoryLow)
            {
                memory = MemoryNormal;
                SetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint));
            }
            CloseHandle(process);
        }
        return restored;
    }

    private static string? _front;

    /// <summary>
    /// The app in front runs at its own speed; once it isn't any more, it gives way again. By program file, since a
    /// browser is many processes. Called every couple of seconds while Turbo follows the game.
    /// </summary>
    public static void FollowFront(IReadOnlyCollection<SlowedApp> apps)
    {
        if (apps.Count == 0) return;
        var front = Native.ProcessPath(Native.FrontProcess());
        if (string.Equals(front, _front, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var app in apps)
        {
            if (app.Path.Equals(front, StringComparison.OrdinalIgnoreCase)) Restore(app);
            else if (app.Path.Equals(_front, StringComparison.OrdinalIgnoreCase)) Slow(app);
        }
        _front = front;
    }

    /// <summary>Priority, throttling and memory priority as they are now (for tests).</summary>
    public static string Describe(int pid)
    {
        var process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process == 0) return "gone";
        try
        {
            uint memory = 0;
            GetProcessInformation(process, ProcessMemoryPriority, &memory, sizeof(uint));
            var throttle = new PowerThrottling { Version = 1 };
            var known = GetProcessInformation(process, ProcessPowerThrottling, &throttle, (uint)sizeof(PowerThrottling));
            return $"priority {GetPriorityClass(process):x}, throttle {(known ? $"{throttle.ControlMask}/{throttle.StateMask}" : "unknown")}, memory {memory}";
        }
        finally { CloseHandle(process); }
    }

    /// <summary>Runs an action on the app's process, unless it ended (its id may belong to another program by now).</summary>
    private static bool With(SlowedApp app, Action<nint> action)
    {
        var process = OpenProcess(SetInformation | QueryLimitedInformation, false, app.Pid);
        if (process == 0) return false;
        try
        {
            if (StartOf(process) != app.Started) return false;
            action(process);
            return true;
        }
        finally { CloseHandle(process); }
    }

    private static void Throttle(nint process, uint control, uint state)
    {
        var throttle = new PowerThrottling { Version = 1, ControlMask = control, StateMask = state };
        SetProcessInformation(process, ProcessPowerThrottling, &throttle, (uint)sizeof(PowerThrottling));
    }

    private static long StartOf(nint process) => GetProcessTimes(process, out var created, out _, out _, out _) ? created : 0;

    /// <summary>Each process and the one that started it.</summary>
    internal static Dictionary<int, int> Parents()
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snapshot == -1) return parents;
        var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
        for (var more = Process32FirstW(snapshot, &entry); more; more = Process32NextW(snapshot, &entry))
            parents[(int)entry.Pid] = (int)entry.Parent;
        CloseHandle(snapshot);
        return parents;
    }

    // ---------- Windows ----------

    private const uint SetInformation = 0x0200, QueryLimitedInformation = 0x1000;
    private const uint Normal = 0x20, BelowNormal = 0x4000, AboveNormal = 0x8000;
    private const uint ExecutionSpeed = 1, MemoryLow = 2, MemoryNormal = 5;
    private const int ProcessMemoryPriority = 0, ProcessPowerThrottling = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottling
    {
        public uint Version, ControlMask, StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry // PROCESSENTRY32W
    {
        public uint Size, Usage, Pid;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int BasePriority;
        public uint Flags;
        public fixed char File[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetPriorityClass(nint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(nint process, uint priority);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessInformation(nint process, int kind, void* information, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int kind, void* information, uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint pid, out uint session);

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ProcessEntry* entry);
}

/// <summary>An app Turbo slowed, with the values to give back. The start time tells it from a later program that
/// got the same process id.</summary>
public sealed class SlowedApp
{
    public int Pid { get; set; }
    public long Started { get; set; }
    public string Path { get; set; } = "";
    public uint Priority { get; set; }
    public uint ThrottleControl { get; set; }
    public uint ThrottleState { get; set; }
    public uint Memory { get; set; }
}
