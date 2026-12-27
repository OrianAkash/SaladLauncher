using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// The controller as a mouse, for the windows that can only be clicked: a game's own launcher or a store that asks
/// something while a game starts, and what they show right after it closed. The left stick moves the pointer (slowly near
/// the middle, quickly at the edge), A is the left button for as long as it is held, and the right stick scrolls.
/// - Only while the window GameStart allows (<see cref="GameStart.PointAt"/>) really has the front. So never in a game,
///   and never in the launcher itself. A button that is down when that ends is let go.
/// - A has to be let go once before it clicks: the press that started the game isn't one.
/// - Something else may turn the controller into a mouse too (Steam's desktop layout). When the pointer keeps moving by
///   itself while the stick is pushed, it is left to that one.
/// - Read together with the controller (Gamepad), a look a frame. Nothing runs when nothing is to be pointed at.
/// Windows lets no program click in one that runs as administrator, unless it does so itself.
/// </summary>
internal sealed unsafe partial class PadMouse(GameStart game, bool place)
{
    private const float Dead = 0.18f, Speed = 1.15f, Curve = 2; // the stick's middle, screen heights a second, how gently it begins
    private const float ScrollDead = 0.25f, ScrollSpeed = 14;      // notches a second
    private const double SmoothMs = 40;
    private const int Notch = 120, ByHand = 12;

    private bool _on, _ready, _down, _elsewhere;
    private bool _place = place;     // into the middle of the window: nobody uses the mouse
    private long _last;
    private nint _window;
    private double _vx, _vy, _restX, _restY, _scroll;
    private ScreenPoint? _at;        // where it was last seen
    private int _foreign;
    private Rect _monitor;

    public GameStart Game => game;

    /// <summary>It was brought here from the corner, and no hand has been on the mouse since.</summary>
    public bool Placed { get; private set; }

    /// <summary>One look at the controller.</summary>
    public void Tick(bool a, float x, float y, float scroll)
    {
        var now = Environment.TickCount64;
        var target = game.PointAt;
        if (target == 0 || Native.InFront() != target) { Off(); return; }
        var ms = _on ? Math.Clamp(now - _last, 1, 50) : 16;
        _last = now;
        if (!_on || _window != target) Begin(target);
        if (!a) _ready = true;

        var at = Where();
        var push = Math.Min(1, MathF.Sqrt(x * x + y * y));
        var moving = push > Dead;
        if (_at is { } was && Math.Abs(at.X - was.X) + Math.Abs(at.Y - was.Y) is var by and > 2)
        {
            if (moving && ++_foreign == 6 && !_elsewhere)
            {
                _elsewhere = true;
                App.Note("controller: something else moves the pointer with it, left to that");
            }
            if (!moving && by > ByHand) (Placed, _place) = (false, false); // the mouse
        }
        else if (moving) _foreign = 0;

        if (moving && !_elsewhere)
        {
            var speed = Math.Pow((push - Dead) / (1 - Dead), Curve) * Speed * (_monitor.Bottom - _monitor.Top) / 1000;
            var share = 1 - Math.Exp(-ms / SmoothMs);
            _vx += (x / push * speed - _vx) * share;
            _vy += (-y / push * speed - _vy) * share;
            var (toX, toY) = (at.X + _restX + _vx * ms, at.Y + _restY + _vy * ms);
            var to = new ScreenPoint((int)Math.Clamp(Math.Floor(toX), _monitor.Left, _monitor.Right - 1), (int)Math.Clamp(Math.Floor(toY), _monitor.Top, _monitor.Bottom - 1));
            (_restX, _restY) = (Math.Clamp(toX - to.X, 0, 1), Math.Clamp(toY - to.Y, 0, 1));
            if (to != at) Move(to);
            at = to;
            _place = true;
        }
        else (_vx, _vy) = (0, 0);
        _at = at;

        if (a && _ready && !_down && !OverLauncher(at) && !ButtonHeld())
        {
            _down = true;
            game.Clicked();
            Button(down: true);
        }
        else if (!a) Release();

        if (Math.Abs(scroll) > ScrollDead)
        {
            _scroll += Math.Sign(scroll) * Math.Pow((Math.Abs(scroll) - ScrollDead) / (1 - ScrollDead), 1.6) * ScrollSpeed * ms / 1000;
            if ((int)_scroll is var notches and not 0) { Wheel(notches * Notch); _scroll -= notches; }
        }
        else _scroll = 0;
    }

    private void Begin(nint window)
    {
        Release();
        if (!_on) _ready = _elsewhere = false;
        (_on, _window, _foreign, _vx, _vy) = (true, window, 0, 0, 0);
        var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        if (GetMonitorInfoW(MonitorFromWindow(window, 2 /* nearest */), ref monitor)) _monitor = monitor.Area;
        _at = Where();
        if (!_place || !GetWindowRect(window, out var r)) return;
        // Also for the next window, when the pointer isn't on it already.
        var at = _at.Value;
        if (Placed && at.X >= r.Left && at.X < r.Right && at.Y >= r.Top && at.Y < r.Bottom) return;
        var middle = new ScreenPoint(Math.Clamp((r.Left + r.Right) / 2, _monitor.Left, _monitor.Right - 1), Math.Clamp((r.Top + r.Bottom) / 2, _monitor.Top, _monitor.Bottom - 1));
        Move(middle);
        _at = middle;
        Placed = true;
    }

    private void Off()
    {
        if (!_on) return;
        Release();
        _on = false;
    }

    private void Release()
    {
        if (!_down) return;
        _down = false;
        Button(down: false);
    }

    /// <summary>It is over: nothing stays pressed, and the pointer goes back to the corner it came from.</summary>
    public void End()
    {
        Off();
        if (Placed && _monitor.Right > _monitor.Left) Move(new ScreenPoint(_monitor.Right - 1, _monitor.Bottom - 1));
        Placed = false;
    }

    private static bool OverLauncher(ScreenPoint at)
    {
        var window = WindowFromPoint(at);
        GetWindowThreadProcessId(window, out var pid);
        return window == 0 || pid == Environment.ProcessId;
    }

    // ---------- What Windows is told ----------

    private static ScreenPoint Where() => DryRun ? _pretend : GetCursorPos(out var at) ? at : default;

    /// <summary>Somebody holds the mouse's own button.</summary>
    private static bool ButtonHeld() => !DryRun && (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0);

    private static void Move(ScreenPoint to)
    {
        if (DryRun) { Pretend(0x200 /* WM_MOUSEMOVE */, 0, _pretend = to); return; }
        // Counted over all screens together, in 65536 steps.
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        if (width <= 0 || height <= 0) return;
        Send((int)((((long)(to.X - left) << 16) + width - 1) / width), (int)((((long)(to.Y - top) << 16) + height - 1) / height), 0, 0x0001 | 0x8000 | 0x4000 /* MOVE, ABSOLUTE, VIRTUALDESK */);
    }

    private static void Button(bool down)
    {
        if (DryRun) { Pretend(down ? 0x201u : 0x202u, down ? 1 : 0, _pretend); return; }
        // Windows swaps the buttons of whoever set it so: this is the main one either way.
        var swapped = GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0;
        Send(0, 0, 0, (down, swapped) switch { (true, false) => 0x0002u, (false, false) => 0x0004u, (true, true) => 0x0008u, _ => 0x0010u });
    }

    private static void Wheel(int by)
    {
        if (DryRun) { Pretend(0x20A /* WM_MOUSEWHEEL */, (nint)(by << 16), _pretend); return; }
        Send(0, 0, by, 0x0800);
    }

    private static void Send(int x, int y, int data, uint flags)
    {
        var input = new Input { X = x, Y = y, Data = data, Flags = flags };
        SendInput(1, &input, sizeof(Input));
    }

    // ---------- For tests ----------

    /// <summary>Tests never touch the mouse, which may be in somebody's hand: with GAMELAUNCHER_MOUSE_DRYRUN=1 the pointer is
    /// only a pretended one, and the window under it is sent the messages it would get.</summary>
    private static readonly bool DryRun = Environment.GetEnvironmentVariable("GAMELAUNCHER_MOUSE_DRYRUN") == "1";
    private static ScreenPoint _pretend;
    private static nint _captured; // the window a button went down in gets the moves until it is up, like Windows does it

    private static void Pretend(uint message, nint how, ScreenPoint at)
    {
        var window = _captured != 0 ? _captured : WindowFromPoint(at);
        if (message == 0x201) _captured = window;
        if (message == 0x202) _captured = 0;
        if (message != 0x200) App.Note($"mouse (dry run): {(message switch { 0x201 => "down", 0x202 => "up", _ => $"wheel {how >> 16}" })} at {at.X},{at.Y}");
        GetWindowThreadProcessId(window, out var pid);
        if (window == 0 || pid == Environment.ProcessId) return;
        var inside = at;
        if (message != 0x20A) ScreenToClient(window, ref inside);
        PostMessageW(window, message, message == 0x200 && _captured != 0 ? 1 : how, (nint)((inside.Y << 16) | (inside.X & 0xFFFF)));
    }

    // ---------- Windows ----------

    private record struct ScreenPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Area, Work; public uint Flags; }

    /// <summary>INPUT with its mouse part, which is the largest.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public ulong Type; // 0: a mouse
        public int X, Y, Data;
        public uint Flags, Time;
        public nint Extra;
    }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, Input* inputs, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out ScreenPoint at);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int what);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(ScreenPoint at);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int pid);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect area);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint window, ref ScreenPoint at);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint how, nint where);
}
