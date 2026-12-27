using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// One PlayStation controller: DualShock 4, DualSense or DualSense Edge, by cable or Bluetooth. Windows doesn't show them
/// to XInput, so this reads the reports they send themselves (HID), the way Steam and games with native support do.
/// The layouts are the ones Linux' driver documents (drivers/hid/hid-playstation.c).
/// - Nothing is taken away from anyone: the controller is opened shared, and games read it as before. When DS4Windows
///   keeps it for itself it can't be opened, and its Xbox controller is what the launcher reads instead.
/// - Read by looking, not by waiting: Windows keeps the last two reports for this handle, and <see cref="Read"/> takes
///   what is there, so a controller that sends 250 (or 800) reports a second costs no more than one look a frame.
/// - Over Bluetooth a controller starts in a simple mode (buttons and sticks only) that old games rely on. Sending it
///   anything switches it to the full one until it is turned off, which breaks it for those games, so it only gets
///   vibration once something else (Steam, a game) has switched it.
/// </summary>
internal sealed unsafe partial class PlayStationPad : IDisposable
{
    private const int Sony = 0x054C;
    private static readonly int[] DualShocks = [0x05C4, 0x09CC, 0x0BA0], DualSenses = [0x0CE6, 0x0DF2];

    private readonly nint _handle;
    private readonly int _outLength;
    private readonly uint _inLength;
    private readonly byte* _report;
    private readonly NativeOverlapped* _reading;
    private readonly bool _canWrite;
    private readonly Lock _writing = new();
    private bool _pending, _closed;
    private byte _sequence;
    private Reading _last;

    public string Path { get; }
    public bool DualSense { get; }
    public bool Bluetooth { get; }

    /// <summary>What a report says. The buttons are XInput's bits (Gamepad.Held), so both kinds are read the same way.</summary>
    internal record struct Reading(Gamepad.Held Buttons, float X, float Y, byte LeftTrigger, byte RightTrigger)
    {
        /// <summary>0 empty to 3 full like XInput's, or null: on its cable, or not told yet.</summary>
        public int? Battery;
        /// <summary>The right stick.</summary>
        public float RightX, RightY;
        /// <summary>A Bluetooth controller something has switched to its full reports.</summary>
        public bool Full;
    }

    private PlayStationPad(string path, bool dualSense, nint handle, bool canWrite, uint inLength, int outLength)
    {
        (Path, DualSense, _handle, _canWrite, _inLength, _outLength) = (path, dualSense, handle, canWrite, inLength, outLength);
        Bluetooth = inLength > 64; // by cable every report is 64 bytes
        _report = (byte*)NativeMemory.AllocZeroed(inLength);
        _reading = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
    }

    // ---------- Finding them ----------

    /// <summary>The paths of the PlayStation controllers that are connected. Their maker and model are in the path, so
    /// nothing else (keyboards, mice) is ever opened to look.</summary>
    public static List<string> Find()
    {
        var found = new List<string>();
        var hid = HidClass;
        // The list can grow between asking for its size and reading it: then once more.
        for (var i = 0; i < 3; i++)
        {
            if (CM_Get_Device_Interface_List_SizeW(out var length, in hid, 0, 0 /* present */) != 0 || length < 2) return found;
            var list = new char[length];
            int result;
            fixed (char* p = list) result = CM_Get_Device_Interface_ListW(in hid, 0, p, length, 0);
            if (result == 0x1A /* CR_BUFFER_SMALL */) continue;
            if (result != 0) return found;
            foreach (var path in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (ModelOf(path) is not null) found.Add(path);
            return found;
        }
        return found;
    }

    /// <summary>Whether the path is a DualSense (true) or DualShock 4 (false), null for anything else. By cable it reads
    /// "vid_054c&amp;pid_0ce6", over Bluetooth "vid&amp;0002054c_pid&amp;0ce6".</summary>
    internal static bool? ModelOf(string path)
    {
        if (Number(path, "vid_", 4) is not { } maker) maker = Number(path, "vid&", 8) ?? 0;
        if ((maker & 0xFFFF) != Sony) return null;
        var model = Number(path, "pid_", 4) ?? Number(path, "pid&", 4) ?? 0;
        return DualSenses.Contains(model) ? true : DualShocks.Contains(model) ? false : null;

        static int? Number(string path, string after, int digits)
        {
            var at = path.IndexOf(after, StringComparison.OrdinalIgnoreCase);
            return at >= 0 && at + after.Length + digits <= path.Length
                   && int.TryParse(path.AsSpan(at + after.Length, digits), System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : null;
        }
    }

    public static PlayStationPad? Open(string path)
    {
        if (ModelOf(path) is not { } dualSense) return null;
        const uint Read = 0x80000000, Write = 0x40000000, ShareAll = 3, OpenExisting = 3, Overlapped = 0x40000000;
        var canWrite = true;
        var handle = CreateFileW(path, Read | Write, ShareAll, 0, OpenExisting, Overlapped, 0);
        if (handle == -1)
        {
            canWrite = false;
            handle = CreateFileW(path, Read, ShareAll, 0, OpenExisting, Overlapped, 0);
        }
        if (handle == -1) return null; // somebody keeps it for themselves (DS4Windows)
        nint about = 0;
        try
        {
            Caps caps = default;
            if (HidD_GetPreparsedData(handle, out about) == 0 || HidP_GetCaps(about, &caps) != 0x110000 /* HIDP_STATUS_SUCCESS */
                || caps.InputReportByteLength < 10)
            {
                CloseHandle(handle);
                return null;
            }
            HidD_SetNumInputBuffers(handle, 2); // only the newest matter
            return new PlayStationPad(path, dualSense, handle, canWrite, caps.InputReportByteLength, caps.OutputReportByteLength);
        }
        finally { if (about != 0) HidD_FreePreparsedData(about); }
    }

    // ---------- Reading ----------

    /// <summary>The newest state. False once the controller is gone.</summary>
    public bool Read(out Reading now)
    {
        now = _last;
        if (_closed) return false;
        for (var i = 0; i < 8; i++)
        {
            if (!_pending)
            {
                *_reading = default;
                if (!ReadFile(_handle, _report, _inLength, 0, _reading) && Marshal.GetLastPInvokeError() != 997 /* ERROR_IO_PENDING */) return false;
                _pending = true;
            }
            if (_reading->InternalLow == 0x103 /* STATUS_PENDING */) break; // nothing newer yet
            _pending = false;
            if (!GetOverlappedResult(_handle, _reading, out var length, false)) return false;
            Parse(new ReadOnlySpan<byte>(_report, (int)length), DualSense, Bluetooth, ref _last);
        }
        now = _last;
        return true;
    }

    /// <summary>One report into what is held. A report of another kind changes nothing.</summary>
    internal static void Parse(ReadOnlySpan<byte> r, bool dualSense, bool bluetooth, ref Reading into)
    {
        if (r.Length < 10) return;
        int sticks, buttons, triggers, power; // where they start
        if (r[0] == 0x01 && (bluetooth || !dualSense)) (sticks, buttons, triggers, power) = (1, 5, 8, bluetooth ? -1 : 30);
        else if (r[0] == 0x01) (sticks, buttons, triggers, power) = (1, 8, 5, 53);
        else if (r[0] == 0x31 && dualSense) (sticks, buttons, triggers, power) = (2, 9, 6, 54);
        else if (r[0] == 0x11 && !dualSense) (sticks, buttons, triggers, power) = (3, 7, 10, 32);
        else return;
        if (r.Length < Math.Max(buttons + 3, triggers + 2) || r.Length <= power) return;

        // The D-pad is a direction, clockwise from up, 8 when it is let go.
        var held = (r[buttons] & 0x0F) switch
        {
            0 => Gamepad.Held.Up, 1 => Gamepad.Held.Up | Gamepad.Held.Right, 2 => Gamepad.Held.Right, 3 => Gamepad.Held.Right | Gamepad.Held.Down,
            4 => Gamepad.Held.Down, 5 => Gamepad.Held.Down | Gamepad.Held.Left, 6 => Gamepad.Held.Left, 7 => Gamepad.Held.Left | Gamepad.Held.Up,
            _ => Gamepad.Held.None,
        };
        void Add(int at, int bit, Gamepad.Held button, ReadOnlySpan<byte> report) { if ((report[buttons + at] & bit) != 0) held |= button; }
        Add(0, 0x10, Gamepad.Held.X, r);    // square
        Add(0, 0x20, Gamepad.Held.A, r);    // cross
        Add(0, 0x40, Gamepad.Held.B, r);    // circle
        Add(0, 0x80, Gamepad.Held.Y, r);    // triangle
        Add(1, 0x01, Gamepad.Held.LB, r);
        Add(1, 0x02, Gamepad.Held.RB, r);
        Add(1, 0x10, Gamepad.Held.View, r); // Share, or Create
        Add(1, 0x20, Gamepad.Held.Menu, r); // Options
        Add(2, 0x01, Gamepad.Held.Home, r); // the PS button

        into.Buttons = held;
        // 0 to 255 with 128 in the middle, and down is up.
        into.X = Math.Clamp((r[sticks] - 128) / 127f, -1, 1);
        into.Y = Math.Clamp((128 - r[sticks + 1]) / 127f, -1, 1);
        into.RightX = Math.Clamp((r[sticks + 2] - 128) / 127f, -1, 1);
        into.RightY = Math.Clamp((128 - r[sticks + 3]) / 127f, -1, 1);
        (into.LeftTrigger, into.RightTrigger) = (r[triggers], r[triggers + 1]);
        into.Full = bluetooth && r[0] != 0x01;
        if (power < 0) return;
        // DualSense: the level in tenths, and how it is charging. DualShock 4: a bit for the cable, and the level.
        var level = r[power] & 0x0F;
        var charging = dualSense ? r[power] >> 4 is 1 or 2 : (r[power] & 0x10) != 0;
        into.Battery = charging ? null : level switch { 0 => 0, <= 3 => 1, <= 6 => 2, _ => 3 };
    }

    // ---------- Vibration ----------

    /// <summary>Sets both motors, 0 for off. Waits for the controller, so not on the window's thread.</summary>
    public void Rumble(byte heavy, byte light)
    {
        if (!_canWrite || (Bluetooth && !_last.Full)) return;
        lock (_writing)
        {
            if (_closed) return;
            var report = RumbleReport(DualSense, Bluetooth, heavy, light, _sequence++);
            if (report.Length < _outLength) Array.Resize(ref report, _outLength); // Windows wants the length the controller names
            var done = CreateEventW(0, 1, 0, 0);
            try
            {
                NativeOverlapped wait = default;
                wait.EventHandle = done;
                fixed (byte* p = report)
                    if (WriteFile(_handle, p, (uint)report.Length, 0, &wait) || Marshal.GetLastPInvokeError() == 997)
                    {
                        if (WaitForSingleObject(done, 200) != 0) CancelIoEx(_handle, &wait);
                        GetOverlappedResult(_handle, &wait, out _, true); // it must be over before its memory goes
                    }
            }
            finally { CloseHandle(done); }
        }
    }

    /// <summary>The report that sets the motors and nothing else (lights and triggers stay as they are).</summary>
    internal static byte[] RumbleReport(bool dualSense, bool bluetooth, byte heavy, byte light, byte sequence)
    {
        if (!bluetooth)
        {
            if (dualSense)
            {
                var r = new byte[48];
                (r[0], r[1], r[3], r[4]) = (0x02, 0x03, light, heavy);
                return r;
            }
            var d = new byte[32];
            (d[0], d[1], d[4], d[5]) = (0x05, 0x01, light, heavy);
            return d;
        }
        var b = new byte[78];
        if (dualSense) (b[0], b[1], b[2], b[3], b[5], b[6]) = (0x31, (byte)(sequence << 4), 0x10, 0x03, light, heavy);
        else (b[0], b[1], b[3], b[6], b[7]) = (0x11, 0xC0, 0x01, light, heavy);
        // Over Bluetooth it ends in a checksum, which counts a byte that isn't sent (0xA2).
        var crc = Crc(0xFFFFFFFF, [0xA2]);
        crc = ~Crc(crc, b.AsSpan(0, 74));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(74), crc);
        return b;

        static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
        {
            foreach (var x in bytes)
            {
                crc ^= x;
                for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320 : 0);
            }
            return crc;
        }
    }

    public void Dispose()
    {
        lock (_writing)
        {
            if (_closed) return;
            _closed = true;
            if (_pending)
            {
                CancelIoEx(_handle, _reading);
                GetOverlappedResult(_handle, _reading, out _, true);
            }
            CloseHandle(_handle);
            NativeMemory.Free(_report);
            NativeMemory.Free(_reading);
        }
    }

    // ---------- Told when one is plugged in ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct Filter
    {
        public uint Size, Flags, Type, Reserved;
        public Guid Class;
        private fixed byte _rest[400 - 16];
    }

    private static volatile bool _changed;
    private static bool _watching;

    /// <summary>True once after a device was plugged in or connected (and the first time).</summary>
    public static bool Changed()
    {
        if (!_watching)
        {
            _watching = true;
            _changed = true;
            var filter = new Filter { Size = (uint)sizeof(Filter), Class = HidClass };
            CM_Register_Notification(&filter, 0, &OnDevice, out _); // for the life of the launcher
        }
        if (!_changed) return false;
        _changed = false;
        return true;
    }

    [UnmanagedCallersOnly]
    private static uint OnDevice(nint notification, nint context, int action, nint data, uint size)
    {
        if (action == 0 /* arrival */) _changed = true;
        return 0;
    }

    // ---------- Windows ----------

    private static readonly Guid HidClass = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    [StructLayout(LayoutKind.Sequential)]
    private struct Caps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        private fixed ushort _rest[17 + 10];
    }

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Device_Interface_List_SizeW(out uint length, in Guid kind, nint device, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Device_Interface_ListW(in Guid kind, nint device, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Register_Notification(Filter* filter, nint context, delegate* unmanaged<nint, nint, int, nint, uint, uint> callback, out nint handle);

    [LibraryImport("hid.dll")]
    private static partial byte HidD_GetPreparsedData(nint device, out nint data);

    [LibraryImport("hid.dll")]
    private static partial byte HidD_FreePreparsedData(nint data);

    [LibraryImport("hid.dll")]
    private static partial int HidP_GetCaps(nint data, Caps* caps);

    [LibraryImport("hid.dll")]
    private static partial byte HidD_SetNumInputBuffers(nint device, uint count);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateFileW(string path, uint access, uint share, nint security, uint how, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(nint file, byte* buffer, uint length, nint read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(nint file, byte* buffer, uint length, nint written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOverlappedResult(nint file, NativeOverlapped* overlapped, out uint length, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(nint file, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateEventW(nint security, int manual, int set, nint name);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint ms);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
