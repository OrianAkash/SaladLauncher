using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace GameLauncher.Services;

/// <summary>What a controller press means to console mode: a direction, or one of the buttons. They are named after the
/// Xbox controller and go by where they are: A is Cross on a PlayStation one, B Circle, X Square and Y Triangle, Menu is
/// Options, View is Create (or Share), and Home the Xbox or PS button.</summary>
public enum Pad { Up, Down, Left, Right, A, B, X, Y, LB, RB, LT, RT, Menu, View, Home }

/// <summary>Which kind of controller is in use, for what its buttons are called.</summary>
public enum PadKind { Xbox, PlayStation }

/// <summary>What a vibration says: the end of a row, or a game starting.</summary>
public enum Buzz { Bump, Launch }

/// <summary>
/// The controllers: Xbox ones (and anything that shows up as one: most PC pads, and PlayStation pads through Steam or
/// DS4Windows) read with XInput, and PlayStation ones read directly (PlayStationPad). WinUI 3 desktop apps get no
/// controller input of their own, so this reads the controllers itself and turns them into presses: buttons fire the
/// moment they go down, and directions (D-pad or left stick) repeat while held, speeding up the longer they are held,
/// like a console menu. All controllers together count as one, so one that shows up twice (DS4Windows makes an Xbox copy
/// of a PlayStation pad) doesn't press twice.
/// It only reads while it is started: fully while the launcher's window is in front (a game in front gets the controller
/// to itself), and only for the Home button (<see cref="HomeOnly"/>) while console mode waits behind a game. Cheap: one
/// look a frame for a controller that is there; empty XInput slots are looked at once every two seconds, since asking an
/// empty slot is the slow case, and for PlayStation ones Windows says when something is plugged in.
/// While something can only be clicked it is a mouse instead (<see cref="Mouse"/>).
/// </summary>
internal sealed partial class Gamepad
{
    /// <summary>Buttons held down, as XInput's bits.</summary>
    [Flags]
    internal enum Held : ushort
    {
        None = 0, Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008, Menu = 0x0010, View = 0x0020,
        LB = 0x0100, RB = 0x0200, Home = 0x0400, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
        Dpad = Up | Down | Left | Right,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public Held Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
        private readonly uint _more; // the call that knows Home writes a little further
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Battery
    {
        public byte Type, Level;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Motors
    {
        public ushort Heavy, Light;
    }

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint GetStatePlain(uint user, out State state);

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static partial uint GetBattery(uint user, byte deviceType, out Battery battery);

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static partial uint SetMotors(uint user, in Motors motors);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string name, nint file, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetProcAddress(nint library, nint ordinal);

    /// <summary>XInput leaves the Xbox button out. The same call with that button in it is there without a name, as number
    /// 100 (Steam and others use it too); without it, everything but Home still works.</summary>
    private static readonly nint GetStateWithHome = GetProcAddress(LoadLibraryExW("xinput1_4.dll", 0, 0x800 /* from System32 */), 100);

    private static unsafe uint GetState(uint user, out State state)
    {
        if (GetStateWithHome == 0) return GetStatePlain(user, out state);
        fixed (State* s = &state) return ((delegate* unmanaged[Stdcall]<uint, State*, uint>)GetStateWithHome)(user, s);
    }

    private const uint Ok = 0;

    private static readonly (Held Bit, Pad Pad)[] Buttons =
    [
        (Held.Home, Pad.Home),
        (Held.A, Pad.A), (Held.B, Pad.B), (Held.X, Pad.X), (Held.Y, Pad.Y),
        (Held.LB, Pad.LB), (Held.RB, Pad.RB), (Held.Menu, Pad.Menu), (Held.View, Pad.View),
    ];

    /// <summary>A press: a button going down, or a direction going down or repeating while held.</summary>
    public event Action<Pad>? Pressed;
    /// <summary>A controller was plugged in, or the last one went away.</summary>
    public event Action? ConnectionChanged;
    /// <summary>The other kind of controller was picked up (<see cref="Kind"/>).</summary>
    public event Action? KindChanged;

    private readonly DispatcherQueue _queue;
    private readonly DispatcherQueueTimer _timer;
    private readonly bool[] _present = new bool[4];
    private readonly Held[] _heldBy = new Held[4];
    private readonly List<(PlayStationPad Pad, Held Held)> _playStations = [];
    private bool _looking;  // for PlayStation controllers, off this thread
    private long _nextLook; // when to look at empty slots again
    private Held _held;     // buttons down at the last read (all pads together)
    private bool _ltHeld, _rtHeld;
    private Pad? _direction;
    private long _directionSince, _nextRepeat;
    private int _repeats;
    private uint _lastXbox;
    private PlayStationPad? _lastPlayStation;
    private long _xboxSoon; // when an Xbox press counts as having picked up that controller

    public Gamepad(DispatcherQueue queue)
    {
        _queue = queue;
        _timer = queue.CreateTimer();
        _timer.Tick += (_, _) => Read();
    }

    public bool Connected => _playStations.Count > 0 || _present.Any(p => p);
    public bool Running => _timer.IsRunning;

    /// <summary>The kind that was used last; until one is used, the one that is connected.</summary>
    public PadKind Kind { get; private set; }

    /// <summary>Only Home is told: a game is in front, and everything else is the game's.</summary>
    public bool HomeOnly { get; private set; }

    /// <summary>What the controller points with. While there is one, only B and Home are presses.</summary>
    public PadMouse? Mouse { get; private set; }

    public void PointWith(PadMouse? mouse)
    {
        if (Mouse == mouse) return;
        Mouse?.End();
        Mouse = mouse;
        if (mouse is null) Swallow(); // what is held was for the mouse
    }

    /// <summary>The direction <see cref="Pressed"/> tells about is being held down, not pressed anew.</summary>
    public bool Repeating => _repeats > 0;

    /// <summary>A button is down right now (as of the last read).</summary>
    public bool AnyHeld => _held != 0 || _ltHeld || _rtHeld || _direction is not null;

    /// <summary>Reads every <paramref name="ms"/> (16 for console mode: a frame; slower when only watching for Menu or Home).</summary>
    public void Start(int ms, bool homeOnly = false)
    {
        // Whatever is held as the launcher comes to the front was for the game.
        if (HomeOnly && !homeOnly) Swallow();
        HomeOnly = homeOnly;
        if (_timer.IsRunning && _timer.Interval.TotalMilliseconds == ms) return;
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        _nextLook = 0; // look at every slot right away
        if (!_timer.IsRunning)
        {
            if (_playStations.Count == 0) LookForPlayStations();
            _timer.Start();
        }
    }

    /// <summary>Stops reading, and forgets what was held: a button held while the window lost focus doesn't
    /// count as a new press when it comes back. PlayStation controllers are let go of, so DS4Windows can take one.</summary>
    public void Stop()
    {
        _timer.Stop();
        _direction = null;
        foreach (var (pad, _) in _playStations) pad.Dispose();
        _playStations.Clear();
        _lastPlayStation = null;
    }

    /// <summary>Buttons held right now are not new presses (for example the Menu press that opened console mode).</summary>
    public void Swallow() => _swallow = true;
    private bool _swallow;

    // ---------- Reading ----------

    private void Read()
    {
        var now = Environment.TickCount64;
        var lookAtEmpty = now >= _nextLook;
        if (lookAtEmpty) _nextLook = now + 2000;
        if (PlayStationPad.Changed()) LookForPlayStations();

        var buttons = Held.None;
        float x = 0, y = 0, scroll = 0;
        byte lt = 0, rt = 0;
        var changed = false;
        // The stick that is pushed furthest wins, if two pads are in use at once.
        void Add(Held held, float sx, float sy, float ry, byte left, byte right)
        {
            buttons |= held;
            if (Math.Abs(ry) > Math.Abs(scroll)) scroll = ry;
            lt = Math.Max(lt, left);
            rt = Math.Max(rt, right);
            if (sx * sx + sy * sy > x * x + y * y) (x, y) = (sx, sy);
        }

        for (uint i = 0; i < 4 && TestPad is null; i++)
        {
            if (!_present[i] && !lookAtEmpty) continue;
            var there = GetState(i, out var s) == Ok;
            if (there != _present[i]) { _present[i] = there; changed = true; }
            if (!there) { _heldBy[i] = Held.None; continue; }
            float sx = s.LeftX / 32767f, sy = s.LeftY / 32767f;
            Add(s.Buttons, sx, sy, s.RightY / 32767f, s.LeftTrigger, s.RightTrigger);
            if (IsUse(s.Buttons, _heldBy[i], sx, sy))
            {
                _lastXbox = i;
                // An Xbox copy of a PlayStation pad presses together with it: that one is the real one.
                if (Kind == PadKind.PlayStation && _xboxSoon == 0) _xboxSoon = now + 100;
            }
            _heldBy[i] = s.Buttons;
        }
        for (var i = _playStations.Count - 1; i >= 0; i--)
        {
            var (pad, held) = _playStations[i];
            if (!pad.Read(out var s))
            {
                pad.Dispose();
                _playStations.RemoveAt(i);
                if (_lastPlayStation == pad) _lastPlayStation = null;
                changed = true;
                continue;
            }
            Add(s.Buttons, s.X, s.Y, s.RightY, s.LeftTrigger, s.RightTrigger);
            if (IsUse(s.Buttons, held, s.X, s.Y))
            {
                _lastPlayStation = pad;
                _xboxSoon = 0;
                SetKind(PadKind.PlayStation);
            }
            _playStations[i] = (pad, s.Buttons);
        }
        if (TestPad is not null) ReadTestPad(Add);
        if (_xboxSoon != 0 && now >= _xboxSoon)
        {
            _xboxSoon = 0;
            SetKind(PadKind.Xbox);
        }
        if (changed)
        {
            if (Kind == PadKind.PlayStation && _playStations.Count == 0 && _present.Any(p => p)) SetKind(PadKind.Xbox);
            else if (_playStations.Count > 0 && !_present.Any(p => p)) SetKind(PadKind.PlayStation);
            ConnectionChanged?.Invoke();
        }

        Mouse?.Tick((buttons & Held.A) != 0, x, y, scroll);
        var ltNow = lt > (_ltHeld ? 60 : 140);
        var rtNow = rt > (_rtHeld ? 60 : 140);
        if (_swallow)
        {
            // Everything held now waits to be let go first.
            _swallow = false;
            _held = buttons;
            (_ltHeld, _rtHeld) = (ltNow, rtNow);
            _direction = Direction(buttons, x, y);
            _directionSince = _nextRepeat = long.MaxValue;
            return;
        }

        var down = buttons & ~_held;
        _held = buttons;
        var (ltDown, rtDown) = (ltNow && !_ltHeld, rtNow && !_rtHeld);
        (_ltHeld, _rtHeld) = (ltNow, rtNow);
        foreach (var (bit, pad) in Buttons)
            if ((down & bit) != 0 && (pad == Pad.Home || (!HomeOnly && (Mouse is null || pad == Pad.B))))
            {
                Pressed?.Invoke(pad);
                if (_swallow) return; // that press changed who the controller is for
            }
        if (HomeOnly || Mouse is not null)
        {
            _direction = null;
            return;
        }
        if (ltDown) Pressed?.Invoke(Pad.LT);
        if (rtDown) Pressed?.Invoke(Pad.RT);

        // Directions: a press at once, then, while held, a repeat after a pause that gets shorter.
        var direction = Direction(buttons, x, y);
        if (direction != _direction)
        {
            _direction = direction;
            _repeats = 0;
            if (direction is { } d)
            {
                _directionSince = now;
                _nextRepeat = now + 380;
                Pressed?.Invoke(d);
            }
            return;
        }
        if (direction is { } held2 && now >= _nextRepeat && _directionSince != long.MaxValue)
        {
            _repeats++;
            _nextRepeat = now + (_repeats < 4 ? 120 : _repeats < 12 ? 85 : 60);
            Pressed?.Invoke(held2);
        }
    }

    /// <summary>Somebody is using this controller: a new button, or the stick pushed over (one lying on a table drifts less).</summary>
    private static bool IsUse(Held now, Held before, float x, float y) => (now & ~before) != 0 || x * x + y * y > 0.3f;

    private void SetKind(PadKind kind)
    {
        if (kind == Kind) return;
        Kind = kind;
        KindChanged?.Invoke();
    }

    /// <summary>The D-pad, else the left stick once it is pushed well over (and until it is mostly let go:
    /// a little give, so a stick resting near the line doesn't flicker on and off).</summary>
    private Pad? Direction(Held buttons, float x, float y)
    {
        if ((buttons & Held.Up) != 0) return Pad.Up;
        if ((buttons & Held.Down) != 0) return Pad.Down;
        if ((buttons & Held.Left) != 0) return Pad.Left;
        if ((buttons & Held.Right) != 0) return Pad.Right;
        var push = MathF.Sqrt(x * x + y * y);
        var stickHeld = _direction is not null && (_held & Held.Dpad) == 0;
        if (push < (stickHeld ? 0.35f : 0.55f)) return null;
        return MathF.Abs(x) > MathF.Abs(y) ? (x > 0 ? Pad.Right : Pad.Left) : (y > 0 ? Pad.Up : Pad.Down);
    }

    /// <summary>Opens the PlayStation controllers that aren't yet. Asking Windows for the list takes a moment, so not on
    /// this thread.</summary>
    private async void LookForPlayStations()
    {
        if (_looking || TestPad is not null) return;
        _looking = true;
        var have = _playStations.Select(p => p.Pad.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = await Task.Run(() =>
        {
            try { return PlayStationPad.Find().Where(p => !have.Contains(p)).Select(PlayStationPad.Open).OfType<PlayStationPad>().ToList(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return []; }
        });
        _looking = false;
        if (found.Count == 0) return;
        if (!_timer.IsRunning)
        {
            foreach (var pad in found) pad.Dispose(); // not wanted any more
            return;
        }
        foreach (var pad in found)
        {
            _playStations.Add((pad, (Held)0xFFFF)); // what is held as it connects is no press
            App.Note($"controller: {(pad.DualSense ? "DualSense" : "DualShock 4")} by {(pad.Bluetooth ? "Bluetooth" : "cable")}");
        }
        if (!_present.Any(p => p)) SetKind(PadKind.PlayStation);
        ConnectionChanged?.Invoke();
    }

    /// <summary>The battery of the controller in use: 0 empty to 3 full, or null when it is wired or has none.</summary>
    public int? BatteryLevel()
    {
        if (_playStations.Count > 0 && (Kind == PadKind.PlayStation || !_present.Any(p => p)))
            return (_lastPlayStation ?? _playStations[0].Pad).Read(out var s) ? s.Battery : null;
        for (uint i = 0; i < 4; i++)
        {
            if (!_present[i] || GetBattery(i, 0 /* the pad itself */, out var b) != Ok) continue;
            // 0 disconnected, 1 wired, 2 alkaline, 3 NiMH, 0xFF unknown
            return b.Type is 2 or 3 or 0xFF ? b.Level : null;
        }
        return null;
    }

    // ---------- Vibration ----------

    private int _buzz;

    /// <summary>A short, light vibration of the controller in use. Off this thread: a Bluetooth controller can take a few
    /// milliseconds to answer.</summary>
    public async void Vibrate(Buzz buzz)
    {
        var (heavy, light, ms) = buzz switch
        {
            Buzz.Launch => (0.35, 0.25, 170),
            _ => (0.0, 0.3, 45),
        };
        var turn = ++_buzz;
        var pad = Kind == PadKind.PlayStation ? _lastPlayStation : null;
        var slot = _lastXbox;
        if (pad is null && !_present[slot]) return;
        await Task.Run(() => Set(heavy, light));
        await Task.Delay(ms);
        if (turn == _buzz) await Task.Run(() => Set(0, 0)); // else the next one is on, and stops itself

        void Set(double h, double l)
        {
            if (pad is not null) pad.Rumble((byte)(h * 255), (byte)(l * 255));
            else SetMotors(slot, new Motors { Heavy = (ushort)(h * 65535), Light = (ushort)(l * 65535) });
        }
    }

    // ---------- For tests ----------

    /// <summary>Tests press buttons without a controller, also while the launcher is behind a game: GAMELAUNCHER_TESTPAD is
    /// a file with "xbox" and the held buttons in hex (xbox 0400 is Home), then both sticks if they are pushed (left x and
    /// y, right x and y, each up to 1), or "dualsense", "dualshock" and the bytes of a cable report in hex. Real controllers
    /// are left alone then, neither read nor vibrated: somebody may be playing with one while a test runs out of sight.</summary>
    private static readonly string? TestPad = Environment.GetEnvironmentVariable("GAMELAUNCHER_TESTPAD");
    private PlayStationPad.Reading _testReading;
    private Held _testHeld;

    private void ReadTestPad(Action<Held, float, float, float, byte, byte> add)
    {
        string[] words;
        try { words = File.ReadAllText(TestPad!).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        if (words.Length < 2) return;
        if (words[0] == "xbox")
        {
            float Stick(int at) => words.Length > at && float.TryParse(words[at], System.Globalization.CultureInfo.InvariantCulture, out var push) ? push : 0;
            _testReading = new PlayStationPad.Reading((Held)Convert.ToUInt16(words[1], 16), Stick(2), Stick(3), 0, 0) { RightX = Stick(4), RightY = Stick(5) };
        }
        else PlayStationPad.Parse(Convert.FromHexString(words[1]), words[0] == "dualsense", bluetooth: false, ref _testReading);
        var s = _testReading;
        add(s.Buttons, s.X, s.Y, s.RightY, s.LeftTrigger, s.RightTrigger);
        if (IsUse(s.Buttons, _testHeld, s.X, s.Y)) SetKind(words[0] == "xbox" ? PadKind.Xbox : PadKind.PlayStation);
        _testHeld = s.Buttons;
    }
}
