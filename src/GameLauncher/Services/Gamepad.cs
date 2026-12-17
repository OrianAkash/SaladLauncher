using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace GameLauncher.Services;

/// <summary>What a controller press means to console mode: a direction, or one of the buttons.</summary>
public enum Pad { Up, Down, Left, Right, A, B, X, Y, LB, RB, LT, RT, Menu, View }

/// <summary>
/// Xbox controllers (and anything that shows up as one: most PC pads, and PlayStation pads through Steam or
/// DS4Windows), read with XInput. WinUI 3 desktop apps get no controller input of their own, so this reads
/// the controller itself and turns it into presses: buttons fire the moment they go down, and directions
/// (D-pad or left stick) repeat while held, speeding up the longer they are held, like a console menu.
/// It only reads while it is started, and the launcher only starts it while its window is in front (a game
/// in front gets the controller to itself). Cheap: one XInputGetState per frame for a pad that is there;
/// empty slots are looked at once every two seconds, since asking an empty slot is the slow case.
/// </summary>
internal sealed partial class Gamepad
{
    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Battery
    {
        public byte Type, Level;
    }

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint GetState(uint user, out State state);

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static partial uint GetBattery(uint user, byte deviceType, out Battery battery);

    private const uint Ok = 0;

    private const ushort DpadUp = 0x0001, DpadDown = 0x0002, DpadLeft = 0x0004, DpadRight = 0x0008,
                         StartButton = 0x0010, BackButton = 0x0020, Lb = 0x0100, Rb = 0x0200,
                         ButtonA = 0x1000, ButtonB = 0x2000, ButtonX = 0x4000, ButtonY = 0x8000;

    private static readonly (ushort Bit, Pad Pad)[] Buttons =
    [
        (ButtonA, Pad.A), (ButtonB, Pad.B), (ButtonX, Pad.X), (ButtonY, Pad.Y),
        (Lb, Pad.LB), (Rb, Pad.RB), (StartButton, Pad.Menu), (BackButton, Pad.View),
    ];

    /// <summary>A press: a button going down, or a direction going down or repeating while held.</summary>
    public event Action<Pad>? Pressed;
    /// <summary>A controller was plugged in, or the last one went away.</summary>
    public event Action? ConnectionChanged;

    private readonly DispatcherQueueTimer _timer;
    private readonly bool[] _present = new bool[4];
    private long _nextLook; // when to look at empty slots again
    private ushort _held;   // buttons down at the last read (all pads together)
    private bool _ltHeld, _rtHeld;
    private Pad? _direction;
    private long _directionSince, _nextRepeat;
    private int _repeats;

    public Gamepad(DispatcherQueue queue)
    {
        _timer = queue.CreateTimer();
        _timer.Tick += (_, _) => Read();
    }

    public bool Connected => _present.Any(p => p);
    public bool Running => _timer.IsRunning;

    /// <summary>Reads every <paramref name="ms"/> (16 for console mode: a frame; slower when only watching for Menu).</summary>
    public void Start(int ms)
    {
        if (_timer.IsRunning && _timer.Interval.TotalMilliseconds == ms) return;
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        _nextLook = 0; // look at every slot right away
        if (!_timer.IsRunning) _timer.Start();
    }

    /// <summary>Stops reading, and forgets what was held: a button held while the window lost focus doesn't
    /// count as a new press when it comes back.</summary>
    public void Stop()
    {
        _timer.Stop();
        _direction = null;
    }

    /// <summary>Buttons held right now are not new presses (for example the Menu press that opened console mode).</summary>
    public void Swallow() => _swallow = true;
    private bool _swallow;

    private void Read()
    {
        var now = Environment.TickCount64;
        var lookAtEmpty = now >= _nextLook;
        if (lookAtEmpty) _nextLook = now + 2000;

        ushort buttons = 0;
        float x = 0, y = 0;
        byte lt = 0, rt = 0;
        var changed = false;
        for (uint i = 0; i < 4; i++)
        {
            if (!_present[i] && !lookAtEmpty) continue;
            var there = GetState(i, out var s) == Ok;
            if (there != _present[i]) { _present[i] = there; changed = true; }
            if (!there) continue;
            buttons |= s.Buttons;
            lt = Math.Max(lt, s.LeftTrigger);
            rt = Math.Max(rt, s.RightTrigger);
            // The stick that is pushed furthest wins, if two pads are in use at once.
            float sx = s.LeftX / 32767f, sy = s.LeftY / 32767f;
            if (sx * sx + sy * sy > x * x + y * y) (x, y) = (sx, sy);
        }
        if (changed) ConnectionChanged?.Invoke();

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

        var down = (ushort)(buttons & ~_held);
        _held = buttons;
        foreach (var (bit, pad) in Buttons)
            if ((down & bit) != 0) Pressed?.Invoke(pad);
        if (ltNow && !_ltHeld) Pressed?.Invoke(Pad.LT);
        if (rtNow && !_rtHeld) Pressed?.Invoke(Pad.RT);
        (_ltHeld, _rtHeld) = (ltNow, rtNow);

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
        if (direction is { } held && now >= _nextRepeat && _directionSince != long.MaxValue)
        {
            _repeats++;
            _nextRepeat = now + (_repeats < 4 ? 120 : _repeats < 12 ? 85 : 60);
            Pressed?.Invoke(held);
        }
    }

    /// <summary>The D-pad, else the left stick once it is pushed well over (and until it is mostly let go:
    /// a little give, so a stick resting near the line doesn't flicker on and off).</summary>
    private Pad? Direction(ushort buttons, float x, float y)
    {
        if ((buttons & DpadUp) != 0) return Pad.Up;
        if ((buttons & DpadDown) != 0) return Pad.Down;
        if ((buttons & DpadLeft) != 0) return Pad.Left;
        if ((buttons & DpadRight) != 0) return Pad.Right;
        var push = MathF.Sqrt(x * x + y * y);
        var stickHeld = _direction is not null && (_held & (DpadUp | DpadDown | DpadLeft | DpadRight)) == 0;
        if (push < (stickHeld ? 0.35f : 0.55f)) return null;
        return MathF.Abs(x) > MathF.Abs(y) ? (x > 0 ? Pad.Right : Pad.Left) : (y > 0 ? Pad.Up : Pad.Down);
    }

    /// <summary>The first connected pad's battery: 0 empty to 3 full, or null when it is wired or has none.</summary>
    public int? BatteryLevel()
    {
        for (uint i = 0; i < 4; i++)
        {
            if (!_present[i] || GetBattery(i, 0 /* the pad itself */, out var b) != Ok) continue;
            // 0 disconnected, 1 wired, 2 alkaline, 3 NiMH, 0xFF unknown
            return b.Type is 2 or 3 or 0xFF ? b.Level : null;
        }
        return null;
    }
}
