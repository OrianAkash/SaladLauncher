using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GameLauncher.Services;

/// <summary>
/// Where the sound goes: the outputs that are plugged in (headphones, speakers, a TV), and switching between them.
/// Windows only lets its own Settings and volume flyout switch, so this uses what those use, IPolicyConfig. It is
/// undocumented, though the same since Windows 7: every answer is checked, and the quick menu leaves the row out when
/// it isn't there.
/// </summary>
internal static unsafe partial class PcControls
{
    public enum OutputKind { Speakers, Headphones, Screen }

    /// <summary>One output.</summary>
    /// <param name="Name">What it is: "Headphones", a screen's name, or what you called it in Windows.</param>
    /// <param name="Device">Which one: "WH 1000XM4". Empty when the name says it all.</param>
    /// <param name="InUse">Games and everything else play on it now.</param>
    public sealed record Output(string Id, string Name, string Device, OutputKind Kind, bool InUse)
    {
        /// <summary>What says the most about it in the room at the end of a line: "Headphones (WH 1000XM4)", or for a long one
        /// the device alone when its name says the kind as well ("Steam Streaming Speakers").</summary>
        public string Full
        {
            get
            {
                const int room = 27;
                if (Device.Length == 0) return Fit(Name, room);
                if (Name.Length + Device.Length + 3 <= room) return $"{Name} ({Device})";
                return Fit(Device.Contains(Name, StringComparison.OrdinalIgnoreCase) ? Device : Name, room);
            }
        }
    }

    private static readonly Guid PolicyConfigClass = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid PolicyConfigId = new("F8679F50-850A-41CF-9C72-430F290290C8");

    /// <summary>Tests: the switch is only written to the log, and the menu shows it as done.</summary>
    private static string? _pretendOutput;

    /// <summary>Windows takes a switch from an app (looked up once).</summary>
    public static bool CanSwitchOutput => _canSwitch ??= WithPolicy(_ => 0) >= 0;
    private static bool? _canSwitch;

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid set, uint id)
    {
        public Guid Set = set;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        private readonly ushort _a, _b, _c;
        public nint Value;
        private readonly nint _more;
    }

    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(PropVariant* value);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(nint memory);

    private static readonly PropertyKey NameKey = new(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);   // "Headphones", or what you called it in Windows
    private static readonly PropertyKey DeviceKey = new(new("026E516E-B814-414B-83CD-856D6FEF4822"), 2); // "WH-1000XM4"
    private static readonly PropertyKey KindKey = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);   // EndpointFormFactor

    /// <summary>The outputs that are plugged in, the way Windows orders them. Empty when there are none, or no answer.
    /// Takes some milliseconds: not on the window's thread.</summary>
    public static List<Output> Outputs()
    {
        var found = new List<Output>();
        var names = new Dictionary<string, int>();
        nint enumerator = 0, all = 0;
        try
        {
            Guid clsid = DeviceEnumeratorClass, iid = DeviceEnumeratorId;
            if (CoCreateInstance(&clsid, 0, 1 /* in process */, &iid, &enumerator) < 0) return found;
            var now = _pretendOutput ?? DefaultOutput(enumerator, 1 /* eMultimedia, the one the volume is for */);
            // IMMDeviceEnumerator::EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out devices)
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, nint*, int>)(*(nint**)enumerator)[3])(enumerator, 0, 1, &all) < 0) return found;
            var list = *(nint**)all;
            uint count;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)list[3])(all, &count) < 0) return found; // GetCount
            for (uint i = 0; i < count; i++)
            {
                nint device = 0, store = 0;
                try
                {
                    if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)list[4])(all, i, &device) < 0) continue; // Item
                    if (IdOf(device) is not { } id) continue;
                    // IMMDevice::OpenPropertyStore(STGM_READ, out store)
                    if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)device)[4])(device, 0, &store) < 0) continue;
                    var kind = Number(store, KindKey) switch
                    {
                        3 or 5 or 6 => OutputKind.Headphones, // headphones, headset, handset
                        9 => OutputKind.Screen,               // HDMI and DisplayPort
                        _ => OutputKind.Speakers,
                    };
                    var (named, deviceName) = (Text(store, NameKey), Text(store, DeviceKey));
                    // Steam's own two, which only carry sound to another PC while Steam streams to it: picked here, nothing is
                    // heard any more. Shown while they are in use, so there is a way back.
                    if (id != now && $"{named} {deviceName}".Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase)) continue;
                    var (name, which) = OutputName(named, deviceName, kind);
                    // Two of the same (two TVs of one make) are told apart by a number.
                    var same = names[name + which] = names.GetValueOrDefault(name + which) + 1;
                    found.Add(new Output(id, same == 1 ? name : $"{name} {same}", which, kind, id == now));
                }
                finally
                {
                    Release(store);
                    Release(device);
                }
            }
            return found;
        }
        finally
        {
            Release(all);
            Release(enumerator);
        }
    }

    /// <summary>Everything plays on this output from now on: games (Windows' "console" role), music and films
    /// ("multimedia") and calls ("communications"). False when Windows didn't take all of it.</summary>
    public static bool UseOutput(string id)
    {
        if (DryRun)
        {
            _pretendOutput = id;
            App.Note("sound: another output (dry run, nothing done)");
            return true;
        }
        var result = WithPolicy(policy =>
        {
            fixed (char* text = id)
                foreach (var role in (int[])[0, 1, 2])
                {
                    // IPolicyConfig::SetDefaultEndpoint(id, role)
                    var set = ((delegate* unmanaged[Stdcall]<nint, char*, int, int>)(*(nint**)policy)[13])(policy, text, role);
                    if (set < 0) return set;
                }
            return 0;
        });
        var took = result >= 0 && DefaultOutputs().All(now => now == id);
        App.Note(took ? "sound: another output" : $"sound: Windows didn't switch the output ({result:x8})");
        return took;
    }

    /// <summary>The output each of the three roles uses now.</summary>
    private static string?[] DefaultOutputs()
    {
        nint enumerator = 0;
        Guid clsid = DeviceEnumeratorClass, iid = DeviceEnumeratorId;
        if (CoCreateInstance(&clsid, 0, 1, &iid, &enumerator) < 0) return [null];
        try { return [DefaultOutput(enumerator, 0), DefaultOutput(enumerator, 1), DefaultOutput(enumerator, 2)]; }
        finally { Release(enumerator); }
    }

    private static string? DefaultOutput(nint enumerator, int role)
    {
        nint device = 0;
        // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, role, out device)
        if (((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)(*(nint**)enumerator)[4])(enumerator, 0, role, &device) < 0) return null;
        try { return IdOf(device); }
        finally { Release(device); }
    }

    private static string? IdOf(nint device)
    {
        nint text;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)device)[5])(device, &text) < 0) return null; // IMMDevice::GetId
        try { return Marshal.PtrToStringUni(text); }
        finally { CoTaskMemFree(text); }
    }

    private delegate int UsePolicy(nint policy);

    private static int WithPolicy(UsePolicy use)
    {
        nint policy = 0;
        Guid clsid = PolicyConfigClass, iid = PolicyConfigId;
        var made = CoCreateInstance(&clsid, 0, 0x17 /* CLSCTX_ALL */, &iid, &policy);
        if (made < 0 || policy == 0) return made < 0 ? made : -1;
        try { return use(policy); }
        finally { Release(policy); }
    }

    private static string? Text(nint store, PropertyKey key)
    {
        PropVariant value;
        if (((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)(*(nint**)store)[5])(store, &key, &value) < 0) return null; // GetValue
        try { return value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Value) : null; }
        finally { PropVariantClear(&value); }
    }

    private static int? Number(nint store, PropertyKey key)
    {
        PropVariant value;
        if (((delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropVariant*, int>)(*(nint**)store)[5])(store, &key, &value) < 0) return null;
        try { return value.Type == 19 /* VT_UI4 */ ? (int)value.Value : null; }
        finally { PropVariantClear(&value); }
    }

    // ---------- Names ----------

    /// <summary>
    /// What Windows calls it, "Headphones (WH-1000XM4 Stereo)", in its two parts and without what doesn't help you pick:
    /// marks like (R), the number Windows puts before a second one, and how the driver plays it. A screen goes by its own
    /// name only: what comes after it is the graphics card's.
    /// </summary>
    internal static (string Name, string Device) OutputName(string? name, string? device, OutputKind kind)
    {
        (name, device) = (Fit(Tidy(name), 32), Fit(Tidy(device), 42));
        if (name.Length == 0) return (device.Length > 0 ? device : "Unknown output", "");
        if (kind == OutputKind.Screen && !name.StartsWith("Digital", StringComparison.OrdinalIgnoreCase)) return (name, "");
        return (name, name.Contains(device, StringComparison.OrdinalIgnoreCase) ? "" : device);
    }

    /// <summary>Whole words only, as many as fit.</summary>
    private static string Fit(string text, int room)
    {
        if (text.Length <= room) return text;
        var cut = text.LastIndexOf(' ', room);
        return cut > room / 2 ? text[..cut] : text[..room].TrimEnd();
    }

    private static string Tidy(string? text) => text is null ? "" : Spaces().Replace(Marks().Replace(text, " "), " ").Trim();

    [GeneratedRegex(@"\((R|TM|C)\)|[®™©_\-‐‑–—]|^\s*\d+- |\b(Stereo|Hands[- ]Free( AG)?( Audio)?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Marks();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
