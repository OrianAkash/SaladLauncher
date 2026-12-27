using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace GameLauncher.Services;

/// <summary>
/// The launcher's place in the tray: its icon and menu, the shortcut that works in every app, and the hidden window
/// both of them (and a second start of the launcher, see OneCopy) talk to. The shortcut is a plain Windows hot key
/// (RegisterHotKey): Windows only tells us when it is pressed, no other key is ever seen, and nothing runs until then.
/// Lives on the window's thread, which already pumps its messages.
/// </summary>
internal sealed unsafe partial class Tray : IDisposable
{
    /// <summary>The icon was clicked, Open was picked, or the launcher was started again.</summary>
    public event Action? OpenAsked;
    /// <summary>Started again with --console.</summary>
    public event Action? ConsoleAsked;
    /// <summary>The shortcut, or Quick launch in the menu.</summary>
    public event Action? QuickAsked;
    public event Action? QuitAsked;
    /// <summary>The PC woke up. Here because this window is always there and hears it.</summary>
    public event Action? Woke;

    public const uint StartedAgainMessage = WmApp + 2;
    private const uint IconMessage = WmApp + 1;

    private static Tray? _current; // the window procedure is static; there is one tray
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private readonly nint _window;
    private readonly uint _taskbarCreated;
    private Shortcut? _shortcut;

    public Tray()
    {
        _current = this;
        var instance = GetModuleHandleW(0);
        fixed (char* name = OneCopy.Name)
        {
            var c = new WindowClass { Size = (uint)sizeof(WindowClass), Procedure = &WindowProc, Instance = instance, ClassName = name };
            RegisterClassExW(&c);
            // A normal window that is never shown: message only windows don't hear that the taskbar was made again.
            _window = CreateWindowExW(0x80 /* WS_EX_TOOLWINDOW */, name, name, 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, instance, 0);
        }
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        AddIcon();
    }

    public void Dispose()
    {
        if (_current != this) return;
        _current = null;
        var data = Data(0);
        Shell_NotifyIconW(NimDelete, &data);
        DestroyWindow(_window); // the shortcut goes with it
    }

    // ---------- The shortcut ----------

    /// <summary>Takes the shortcut (null: gives it up). False when another app already has it.</summary>
    public bool SetShortcut(Shortcut? shortcut)
    {
        if (_shortcut is not null) UnregisterHotKey(_window, 1);
        _shortcut = null;
        if (shortcut is not { } s) return true;
        if (!RegisterHotKey(_window, 1, s.Modifiers | 0x4000 /* MOD_NOREPEAT */, s.Key)) return false;
        _shortcut = s;
        return true;
    }

    // ---------- The icon ----------

    private void AddIcon()
    {
        var data = Data(NifMessage | NifIcon | NifTip | NifShowTip);
        data.Callback = IconMessage;
        data.Icon = Native.AppIcon(GetSystemMetrics(49 /* SM_CXSMICON */));
        Put(data.Tip, 128, "Salad Launcher");
        // Right after signing in the taskbar may not be there yet: it says so when it is (TaskbarCreated).
        if (!Shell_NotifyIconW(NimAdd, &data)) return;
        data.Version = 4; // NOTIFYICON_VERSION_4: clicks and keys arrive as what they mean, with a place on the screen
        Shell_NotifyIconW(NimSetVersion, &data);
    }

    /// <summary>A Windows notification from the icon.</summary>
    public void Notify(string title, string text)
    {
        var data = Data(NifInfo);
        Put(data.InfoTitle, 64, title);
        Put(data.Info, 256, text);
        data.InfoFlags = 0x4 | 0x20; // NIIF_USER | NIIF_LARGE_ICON: the launcher's own icon
        data.BalloonIcon = Native.AppIcon(GetSystemMetrics(11 /* SM_CXICON */));
        Shell_NotifyIconW(NimModify, &data);
    }

    private NotifyIconData Data(uint flags) => new() { Size = (uint)sizeof(NotifyIconData), Window = _window, Id = 1, Flags = flags };

    private static void Put(char* at, int room, string text)
    {
        var n = Math.Min(text.Length, room - 1);
        for (var i = 0; i < n; i++) at[i] = text[i];
        at[n] = '\0';
    }

    // ---------- The menu ----------

    private void ShowMenu(int x, int y)
    {
        DarkMenus();
        var menu = CreatePopupMenu();
        AppendMenuW(menu, 0, 1, "Open Salad Launcher");
        AppendMenuW(menu, 0, 2, _shortcut is { } s ? $"Quick launch\t{s}" : "Quick launch");
        AppendMenuW(menu, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenuW(menu, 0, 3, "Quit");
        SetMenuDefaultItem(menu, 1, 0);
        SetForegroundWindow(_window); // without it the menu stays up when you click somewhere else
        var align = GetSystemMetrics(40 /* SM_MENUDROPALIGNMENT */) != 0 ? 8u : 0;
        var picked = TrackPopupMenuEx(menu, align | 0x20 /* TPM_BOTTOMALIGN */ | 0x2 /* TPM_RIGHTBUTTON */ | 0x100 /* TPM_RETURNCMD */, x, y, _window, 0);
        DestroyMenu(menu);
        Raise(picked switch { 1 => OpenAsked, 2 => QuickAsked, 3 => QuitAsked, _ => null });
    }

    private static bool _dark;

    /// <summary>The menu is dark like the rest of the launcher. Windows has no documented way to ask for that, only
    /// this one every dark tray menu uses; without it the menu is simply light.</summary>
    private static void DarkMenus()
    {
        if (_dark) return;
        _dark = true;
        try
        {
            SetPreferredAppMode(2 /* ForceDark */);
            FlushMenuThemes();
        }
        catch (EntryPointNotFoundException) { }
    }

    // ---------- Messages ----------

    /// <summary>On the next turn of the window's loop, not inside the message: what follows shows windows and may take a while.</summary>
    private void Raise(Action? action)
    {
        if (action is not null) _queue.TryEnqueue(() => action());
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (_current is { } tray && tray._window == window)
            switch (message)
            {
                case 0x0312: // WM_HOTKEY
                    tray.Raise(tray.QuickAsked);
                    return 0;
                case StartedAgainMessage:
                    tray.Raise((OneCopy.Ask)wParam switch
                    {
                        OneCopy.Ask.Console => tray.ConsoleAsked,
                        OneCopy.Ask.Nothing => null,
                        _ => tray.OpenAsked,
                    });
                    return 0;
                case IconMessage:
                    switch ((uint)lParam & 0xFFFF)
                    {
                        case 0x400 or 0x401 or 0x405: // NIN_SELECT, NIN_KEYSELECT, NIN_BALLOONUSERCLICK
                            tray.Raise(tray.OpenAsked);
                            break;
                        case 0x007B: // WM_CONTEXTMENU, with where in wParam
                            tray.ShowMenu((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                            break;
                    }
                    return 0;
                case 0x0218: // WM_POWERBROADCAST
                    if (wParam == 0x12 /* PBT_APMRESUMEAUTOMATIC: after any sleep, once */) tray.Raise(tray.Woke);
                    return 1;
                case var m when m == tray._taskbarCreated && m != 0: // Explorer started (again): its tray is empty
                    tray.AddIcon();
                    break;
            }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    // ---------- Windows (shellapi.h, winuser.h) ----------

    private const uint WmApp = 0x8000;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10, NifShowTip = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconData // NOTIFYICONDATAW
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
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

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, NotifyIconData* data);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(uint exStyle, char* className, char* title, uint style, int x, int y, int width, int height,
                                                nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint area);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial int SetPreferredAppMode(int mode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
