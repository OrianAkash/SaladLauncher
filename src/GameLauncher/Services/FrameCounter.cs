using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// Counts the frames each program shows, from the events Windows' own graphics stack writes every time a frame is
/// presented (Event Tracing for Windows, the way PresentMon and the Xbox Game Bar counter read frame rates).
/// Nothing is put into the game: no injection, no hooks, nothing an anti cheat could object to.
///
/// Three kinds of present are counted, per process:
///   DXGI Present_Start (Direct3D 10, 11 and 12, and Vulkan or OpenGL games that present through DXGI),
///   D3D9 Present_Start (Direct3D 9),
///   DxgKrnl Present_Info (the kernel's present, which every API ends in, so Vulkan and OpenGL games that
///   present on their own still count).
/// A DXGI or D3D9 frame also makes a kernel present, so a process that presented through DXGI or D3D9 lately is
/// counted by those alone and its kernel presents are left out: no frame is counted twice.
///
/// Starting a session needs admin rights or membership of Performance Log Users (FrameRate.HasAccess).
/// Events arrive on a thread of their own (ProcessTrace) a fifth of a second at a time.
/// </summary>
internal static unsafe partial class FrameCounter
{
    /// <summary>Sessions are named after the launcher process that owns them, so one left behind by a launcher
    /// that crashed can be told apart from one in use and stopped (<see cref="StopLeftovers"/>).</summary>
    private const string SessionPrefix = "Salad Launcher frames ";

    private static readonly Guid Dxgi = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
    private static readonly Guid D3D9 = new("783aca0a-790e-4d7f-8451-aa850511c6b9");
    private static readonly Guid DxgKrnl = new("802ec45a-1e99-4b83-9920-87c98277ba9d");
    private const ushort DxgiPresentStart = 42, D3D9PresentStart = 1, KernelPresentInfo = 184;

    /// <summary>Frames one process presented: how many so far and when the last one was (QPC, like Stopwatch).</summary>
    public readonly record struct Count(long Frames, long At);

    private sealed class Counts
    {
        public long Runtime, RuntimeAt, Kernel, KernelAt;
    }

    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, Counts> ByProcess = [];
    private static int _timedPid;
    private static FrameTimes? _times;
    private static long _timedAt;

    /// <summary>Which program's frame times to keep, and where (none: 0 and null). Only while it is on screen: a game
    /// in the background often slows itself down, which would say nothing about how it plays.</summary>
    public static void Time(int pid, FrameTimes? times)
    {
        lock (Gate)
        {
            if (pid == _timedPid && times == _times) return;
            (_timedPid, _times, _timedAt) = (pid, times, 0);
        }
    }
    private static ulong _session, _trace;
    private static string? _name;
    private static Thread? _reader;

    public static bool Running => _session != 0;

    private static readonly Lock UseGate = new();
    private static int _users;

    /// <summary>Counts for as long as anyone needs it: the FPS counter, and the loading screen of a game that is starting
    /// (GameStart). Each <see cref="Use"/> that returns 0 is given back with <see cref="Done"/>. Returns what
    /// <see cref="Start"/> does.</summary>
    public static int Use()
    {
        lock (UseGate)
        {
            var error = Start();
            if (error == 0) _users++;
            return error;
        }
    }

    public static void Done()
    {
        lock (UseGate)
            if (--_users == 0) Stop();
    }

    /// <summary>Starts counting. Returns 0, or the Windows error (5 = access denied: not admin, not a Performance
    /// Log User).</summary>
    private static int Start()
    {
        if (Running) return 0;
        _name = SessionPrefix + Environment.ProcessId;
        var props = NewProperties(out var size);
        try
        {
            var error = StartTraceW(out var session, _name, ForStart(props, size));
            if (error == ErrorAlreadyExists)
            {
                // Left from a launcher that had the same process id and crashed: start it fresh.
                Stop(_name);
                error = StartTraceW(out session, _name, ForStart(props, size));
            }
            if (error != 0) return error;
            _session = session;
        }
        finally { NativeMemory.Free(props); }

        var enabled = Enable(Dxgi, 0x8000000000000002, DxgiPresentStart);
        if (enabled == 0) enabled = Enable(D3D9, 0x8000000000000002, D3D9PresentStart);
        if (enabled == 0) enabled = Enable(DxgKrnl, 0x0000000008000000, KernelPresentInfo);
        if (enabled != 0)
        {
            StopSession();
            return enabled;
        }

        fixed (char* name = _name)
        {
            var log = new EventTraceLogfileW
            {
                LoggerName = name,
                ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord | ProcessTraceModeRawTimestamp,
                EventRecordCallback = &OnEvent,
            };
            _trace = OpenTraceW(&log);
        }
        if (_trace == InvalidTrace)
        {
            var error = Marshal.GetLastPInvokeError();
            _trace = 0;
            StopSession();
            return error == 0 ? 1 : error;
        }

        var trace = _trace;
        _reader = new Thread(() => Read(trace)) { IsBackground = true, Name = "Frame counter" };
        _reader.Start();
        return 0;
    }

    /// <summary>Hands events to <see cref="OnEvent"/> until the session stops.</summary>
    private static void Read(ulong trace) => ProcessTrace(&trace, 1, null, null);

    /// <summary>Stops counting and forgets every count. Quick: the session stops, and its reader thread ends with it.</summary>
    private static void Stop()
    {
        StopSession();
        if (_trace != 0)
        {
            CloseTrace(_trace);
            _trace = 0;
        }
        _reader?.Join(1000);
        _reader = null;
        lock (Gate) ByProcess.Clear();
    }

    /// <summary>Has the frames counted so far handed over now, instead of within a fifth of a second.</summary>
    public static void Flush()
    {
        lock (UseGate)
        {
            if (_session == 0) return;
            var props = NewProperties(out _);
            ControlTraceW(_session, null, props, EventTraceControlFlush);
            NativeMemory.Free(props);
        }
    }

    private static void StopSession()
    {
        if (_session == 0) return;
        _session = 0;
        if (_name is not null) Stop(_name);
    }

    /// <summary>What a process has presented: through DXGI or D3D9 if it did lately (within 2 s of its last kernel
    /// present), else its kernel presents. Null if it never presented.</summary>
    public static (Count Count, bool Runtime)? For(int pid)
    {
        lock (Gate)
        {
            if (!ByProcess.TryGetValue(pid, out var c)) return null;
            var runtime = c.RuntimeAt != 0 && c.KernelAt - c.RuntimeAt < Stopwatch.Frequency * 2;
            return runtime ? (new Count(c.Runtime, c.RuntimeAt), true) : (new Count(c.Kernel, c.KernelAt), false);
        }
    }

    /// <summary>Every process that presented, with both of its counts (for the log and for tests).</summary>
    public static List<(int Pid, long Runtime, long Kernel)> All()
    {
        lock (Gate) return ByProcess.Select(p => (p.Key, p.Value.Runtime, p.Value.Kernel)).ToList();
    }

    /// <summary>Forgets processes that haven't presented for a minute, so the list stays as short as what's on screen.</summary>
    public static void Prune(long now)
    {
        lock (Gate)
        {
            var old = now - Stopwatch.Frequency * 60;
            foreach (var (pid, c) in ByProcess)
                if (Math.Max(c.RuntimeAt, c.KernelAt) < old) ByProcess.Remove(pid);
        }
    }

    /// <summary>One event: ETW calls this on the reader thread for every present on the PC (a few hundred a second).</summary>
    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* e)
    {
        ref var h = ref e->EventHeader;
        bool runtime;
        switch (h.EventDescriptor.Id)
        {
            case DxgiPresentStart when h.ProviderId == Dxgi:
                // Payload: the swap chain (a pointer, 4 bytes in a 32 bit game), then the present flags.
                // DXGI_PRESENT_TEST only asks whether a frame could be shown: no frame.
                var offset = (h.Flags & EventHeaderFlag32BitHeader) != 0 ? 4 : 8;
                if (e->UserDataLength >= offset + 4 && (*(uint*)((byte*)e->UserData + offset) & 1) != 0) return;
                runtime = true;
                break;
            case D3D9PresentStart when h.ProviderId == D3D9:
                runtime = true;
                break;
            case KernelPresentInfo when h.ProviderId == DxgKrnl:
                runtime = false;
                break;
            default:
                return;
        }

        var pid = (int)h.ProcessId;
        var at = h.TimeStamp;
        lock (Gate)
        {
            if (!ByProcess.TryGetValue(pid, out var c)) ByProcess[pid] = c = new Counts();
            if (runtime) { c.Runtime++; c.RuntimeAt = at; }
            else { c.Kernel++; c.KernelAt = at; }

            if (pid != _timedPid || _times is null) return;
            if (!runtime && c.RuntimeAt != 0 && at - c.RuntimeAt < Stopwatch.Frequency * 2) return; // the same frame again (see For)
            if (_timedAt != 0) _times.Add((at - _timedAt) * 1000.0 / Stopwatch.Frequency);
            _timedAt = at;
        }
    }

    private static int Enable(Guid provider, ulong keywords, ushort eventId)
    {
        // Only the one event: providers write many more under the same keyword (DxgKrnl a few per refresh), and
        // ETW drops the rest before they are written, so they cost the game nothing more.
        var filter = stackalloc byte[6];
        filter[0] = 1; // FilterIn
        filter[1] = 0;
        *(ushort*)(filter + 2) = 1; // Count
        *(ushort*)(filter + 4) = eventId;
        var descriptor = new EventFilterDescriptor { Ptr = (ulong)filter, Size = 6, Type = EventFilterTypeEventId };
        var parameters = new EnableTraceParameters
        {
            Version = 2,
            EnableFilterDesc = &descriptor,
            FilterDescCount = 1,
        };
        return EnableTraceEx2(_session, &provider, EventControlCodeEnableProvider, TraceLevelVerbose, keywords, 0, 0, &parameters);
    }

    // ---------- Sessions left behind ----------

    /// <summary>
    /// Stops counting sessions whose launcher is gone (it crashed or was ended mid game: Windows keeps a session
    /// until it is stopped or the PC restarts). A session of a launcher that's still running is left alone.
    /// </summary>
    public static void StopLeftovers()
    {
        const int max = 64;
        var all = stackalloc EventTraceProperties*[max];
        for (var i = 0; i < max; i++) all[i] = NewProperties(out _);
        try
        {
            if (QueryAllTracesW(all, max, out var count) != 0) return;
            for (var i = 0; i < count; i++)
            {
                var name = new string((char*)((byte*)all[i] + all[i]->LoggerNameOffset));
                if (!name.StartsWith(SessionPrefix, StringComparison.Ordinal)) continue;
                if (int.TryParse(name.AsSpan(SessionPrefix.Length), out var pid) && LauncherRunning(pid)) continue;
                Stop(name);
            }
        }
        finally
        {
            for (var i = 0; i < max; i++) NativeMemory.Free(all[i]);
        }
    }

    private static bool LauncherRunning(int pid) =>
        pid == Environment.ProcessId
        || Native.ProcessPath(pid) is { } path && Path.GetFileName(path).Equals(Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);

    private static void Stop(string name)
    {
        var props = NewProperties(out _);
        ControlTraceW(0, name, props, EventTraceControlStop);
        NativeMemory.Free(props);
    }

    private const int NameRoom = 1024; // bytes for each name ETW writes back after the properties

    /// <summary>Properties with room after them for the session's name and file name, which ETW fills in when
    /// asked about a session.</summary>
    private static EventTraceProperties* NewProperties(out uint size)
    {
        size = (uint)(sizeof(EventTraceProperties) + 2 * NameRoom);
        var props = (EventTraceProperties*)NativeMemory.AllocZeroed(size);
        props->Wnode.BufferSize = size;
        props->LoggerNameOffset = (uint)sizeof(EventTraceProperties);
        props->LogFileNameOffset = (uint)(sizeof(EventTraceProperties) + NameRoom);
        return props;
    }

    /// <summary>A real time session (no file), small buffers handed over every 200 ms, QPC time stamps.</summary>
    private static EventTraceProperties* ForStart(EventTraceProperties* props, uint size)
    {
        NativeMemory.Clear(props, size);
        props->Wnode.BufferSize = size;
        props->Wnode.Flags = WnodeFlagTracedGuid;
        props->Wnode.ClientContext = 1; // time stamps from the performance counter, the same clock as Stopwatch
        props->LogFileMode = EventTraceRealTimeMode | EventTraceUseMsFlushTimer;
        props->FlushTimer = 200; // ms: events reach us within a fifth of a second
        props->BufferSize = 16; // KB
        props->MinimumBuffers = 4;
        props->MaximumBuffers = 16;
        props->LoggerNameOffset = (uint)sizeof(EventTraceProperties);
        props->LogFileNameOffset = 0; // no file
        return props;
    }

    // ---------- Windows (evntrace.h, evntcons.h) ----------

    private const int ErrorAlreadyExists = 183;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceRealTimeMode = 0x00000100, EventTraceUseMsFlushTimer = 0x00000010;
    private const uint EventTraceControlStop = 1, EventTraceControlFlush = 3;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelVerbose = 5;
    private const uint EventFilterTypeEventId = 0x80000200;
    private const uint ProcessTraceModeRealTime = 0x00000100, ProcessTraceModeRawTimestamp = 0x00001000,
                       ProcessTraceModeEventRecord = 0x10000000;
    private const ushort EventHeaderFlag32BitHeader = 0x0020;
    private const ulong InvalidTrace = ulong.MaxValue;

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public nint LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventFilterDescriptor
    {
        public ulong Ptr;
        public uint Size, Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnableTraceParameters
    {
        public uint Version, EnableProperty, ControlFlags;
        public Guid SourceId;
        public EventFilterDescriptor* EnableFilterDesc;
        public uint FilterDescCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventDescriptor
    {
        public ushort Id;
        public byte Version, Channel, Level, Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EventDescriptor EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public EventHeader EventHeader;
        public uint BufferContext;
        public ushort ExtendedDataCount, UserDataLength;
        public void* ExtendedData, UserData, UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeader // 48 bytes, only here to keep EVENT_TRACE_LOGFILEW's layout
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId, ParentInstanceId;
        public Guid ParentGuid;
        public void* MofData;
        public uint MofLength, ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
        public Guid LogInstanceGuid;
        public char* LoggerName, LogFileName;
        public fixed byte TimeZone[172];
        public long BootTime, PerfFreq, StartTime;
        public uint ReservedFlags, BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceLogfileW
    {
        public char* LogFileName, LoggerName;
        public long CurrentTime;
        public uint BuffersRead, ProcessTraceMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public void* BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public delegate* unmanaged<EventRecord*, void> EventRecordCallback;
        public uint IsKernelTrace;
        public void* Context;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StartTraceW(out ulong session, string name, EventTraceProperties* properties);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ControlTraceW(ulong session, string? name, EventTraceProperties* properties, uint code);

    [LibraryImport("advapi32.dll")]
    private static partial int QueryAllTracesW(EventTraceProperties** properties, uint count, out uint found);

    [LibraryImport("advapi32.dll")]
    private static partial int EnableTraceEx2(ulong session, Guid* provider, uint code, byte level, ulong matchAny,
                                              ulong matchAll, uint timeout, EnableTraceParameters* parameters);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial ulong OpenTraceW(EventTraceLogfileW* logfile);

    [LibraryImport("advapi32.dll")]
    private static partial int ProcessTrace(ulong* handles, uint count, long* start, long* end);

    [LibraryImport("advapi32.dll")]
    private static partial int CloseTrace(ulong trace);

    /// <summary>How long each frame of one game took, counted in steps of a tenth of a millisecond: enough for its
    /// average and its lows over hours of play, in a fixed 20 KB.</summary>
    public sealed class FrameTimes
    {
        private const double Step = 0.1;
        private readonly int[] _steps = new int[5000]; // up to half a second
        private long _frames;
        private double _ms;

        /// <summary>One frame. A longer gap than half a second is loading or a pause, not a frame.</summary>
        public void Add(double ms)
        {
            var step = (int)(ms / Step);
            if (step < 0 || step >= _steps.Length) return;
            _steps[step]++;
            _frames++;
            _ms += ms;
        }

        /// <summary>Minutes on screen, average FPS, and the 1% low (99 of 100 frames were at least this fast). Null
        /// for less than ten seconds of play.</summary>
        public (double Minutes, double Average, double Low)? Summary()
        {
            if (_ms < 10_000) return null;
            long slowest = 0;
            var step = _steps.Length - 1;
            for (; step > 0; step--)
                if ((slowest += _steps[step]) * 100 >= _frames) break;
            return (_ms / 60_000, _frames * 1000 / _ms, 1000 / ((step + 0.5) * Step));
        }
    }

    /// <summary>Struct sizes as Windows has them on 64 bit, checked by the test harness.</summary>
    internal static (int Properties, int Logfile, int Record, int Parameters) Sizes() =>
        (sizeof(EventTraceProperties), sizeof(EventTraceLogfileW), sizeof(EventRecord), sizeof(EnableTraceParameters));
}
