using System.Numerics;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace GameLauncher;

/// <summary>
/// What the quick menu shows of the PC and changes there: where the sound goes (Services/PcControls.Sound.cs), HDR
/// (Services/PcControls.Hdr.cs) and launcher updates (Services/Updater.cs, MainWindow.Update.cs).
/// Asking Windows takes a moment, so it is done off the window's thread: once when console mode comes to the front, so the
/// menu opens with all its lines, and again each time it opens. An answer that is the same moves nothing.
/// </summary>
public sealed partial class ConsoleView
{
    private bool _followsOutput;

    /// <summary>Follows the rest of the PC as far as something shows it: whether other apps play music while console mode
    /// is in front, everything in the menu while that is open, and nothing at all behind a game.</summary>
    private void FollowPc()
    {
        NowPlaying.Watch(!_awake ? NowPlaying.Look.Nothing : _menuOpen ? NowPlaying.Look.Everything : NowPlaying.Look.Playing);
        var output = _awake && _menuOpen;
        if (output != _followsOutput)
        {
            _followsOutput = output;
            if (output) Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += OnOutputChanged;
            else Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged -= OnOutputChanged;
        }
        if (_awake) LookAtPc();
    }

    /// <summary>Headphones were plugged in, or somebody switched in Windows.</summary>
    private void OnOutputChanged(object sender, Windows.Media.Devices.DefaultAudioRenderDeviceChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => LookAtPc(volume: true));

    private int _pcTicket;

    private async void LookAtPc(bool volume = false)
    {
        var ticket = ++_pcTicket;
        var window = _host.Window;
        var (can, outputs, hdr, level) = await Task.Run(() =>
            (PcControls.CanSwitchOutput, PcControls.Outputs(), PcControls.Hdr(window), volume ? PcControls.Volume() : null));
        if (ticket != _pcTicket) return; // a newer look is under way
        (_canSwitchOutput, _outputs) = (can, outputs);
        if (!_hdrBusy) _hdr = hdr;
        if (volume) (_volumeKnown, _volume) = level is { } v ? (true, v.Muted ? 0 : v.Level) : (false, 0);
        FillOutputs();
        MenuChanged();
    }

    // ---------- Sound output ----------

    private readonly MenuPage _soundMenu = new("Sound");
    private readonly Dictionary<PcControls.Output, MenuRow> _outputRows = [];
    private List<PcControls.Output> _outputs = [];
    private bool _canSwitchOutput;

    private PcControls.Output? OutputInUse => _outputs.Find(o => o.InUse);

    private MenuRow SoundRow()
    {
        _soundMenu.Opening = () => LookAtPc(); // something may have been plugged in since
        _soundMenu.Start = () => OutputInUse is { } now ? RowOf(now) : null;
        return new MenuRow("\uE7F5", "Sound")
        {
            Shown = () => _canSwitchOutput && _outputs.Count > 0,
            Value = () => OutputInUse?.Full ?? "",
            Opens = _soundMenu,
        };
    }

    private void FillOutputs()
    {
        _soundMenu.Rows.Clear();
        foreach (var output in _outputs) _soundMenu.Rows.Add(RowOf(output));
    }

    /// <summary>The same line for the same output, so the highlight stays where it is when the list is looked at again.</summary>
    private MenuRow RowOf(PcControls.Output output)
    {
        var key = output with { InUse = false };
        if (_outputRows.TryGetValue(key, out var row)) return row;
        var glyph = output.Kind switch
        {
            PcControls.OutputKind.Headphones => "\uE7F6",
            PcControls.OutputKind.Screen => "\uE7F4",
            _ => "\uE7F5",
        };
        return _outputRows[key] = new MenuRow(glyph, output.Name)
        {
            Under = output.Device.Length > 0 ? output.Device : null,
            Height = output.Device.Length > 0 ? 76 : 62,
            Checked = () => OutputInUse?.Id == key.Id,
            Act = () => UseOutput(key.Id),
        };
    }

    private async void UseOutput(string id)
    {
        if (OutputInUse?.Id == id) { UiSound.Play(UiSound.Kind.Bump); return; }
        var ticket = ++_pcTicket;
        var (took, outputs, level) = await Task.Run(() => (PcControls.UseOutput(id), PcControls.Outputs(), PcControls.Volume()));
        UiSound.Play(took ? UiSound.Kind.Toggle : UiSound.Kind.Bump); // heard on the one it is now
        if (ticket != _pcTicket) return;
        _outputs = outputs;
        (_volumeKnown, _volume) = level is { } v ? (true, v.Muted ? 0 : v.Level) : (false, 0); // each output has its own
        FillOutputs();
        MenuChanged();
    }

    // ---------- HDR ----------

    private PcControls.HdrState? _hdr; // null: this screen has none
    private bool _hdrBusy;

    private MenuRow HdrRow() => new("\uE706", "HDR")
    {
        Shown = () => _hdr is not null,
        On = () => _hdr is { On: true },
        Blocked = () => _hdrBusy || _hdr is { Held: true },
        Act = SwitchHdr,
    };

    private async void SwitchHdr()
    {
        var on = _hdr is not { On: true };
        (_hdrBusy, _hdr) = (true, new PcControls.HdrState(on, false)); // shown at once; what Windows made of it follows
        var window = _host.Window;
        var now = await Task.Run(() => PcControls.SetHdr(window, on));
        (_hdrBusy, _hdr) = (false, now);
        MenuChanged();
        LookAtPc(); // a look from before the switch may still be on its way, and a screen that restarts can take its sound along
    }

    // ---------- New games ----------

    private string _lookSays = ""; // what came out of it, while Settings stays open
    private bool _looking;

    /// <summary>In Settings: looks through the stores for games installed or removed meanwhile. Console mode does it by itself
    /// too (MainWindow.LookSoon), for the one that was installed just now.</summary>
    private MenuRow LookRow() => new("\uE72C", "Look for new games") { Rule = true, Value = () => _lookSays, Act = LookForGames };

    private async void LookForGames()
    {
        if (_looking) { UiSound.Play(UiSound.Kind.Bump); return; }
        _looking = true;
        UiSound.Play(UiSound.Kind.Accept);
        Say("Looking");
        var started = Environment.TickCount64;
        var found = await _host.LookForGames();
        await Task.Delay((int)Math.Max(0, 500 - (Environment.TickCount64 - started))); // or it only flashes
        _looking = false;
        Say(found switch { null => "Could not check all", 0 => "Nothing new", 1 => "1 new game", { } n => $"{n} new games" });

        void Say(string text)
        {
            _lookSays = text;
            MenuChanged();
        }
    }

    // ---------- Updates ----------

    private string _updateSays = ""; // what came out of the last check, while Settings stays open
    private bool _checkingUpdate;

    private MenuRow UpdateRow() => new("\uE896", () => $"Update to {_host.UpdateReady}")
    {
        Shown = () => _host.UpdateReady is not null,
        Blocked = () => _running is not null, // it would restart with a game open
        Act = AskUpdate,
    };

    /// <summary>In Settings: the version in use. A looks for a newer one, and says at the end of the line what came out.</summary>
    private MenuRow VersionRow() => new("\uE946", $"Version {Updater.Version}")
    {
        Blocked = () => _host.UpdateReady is not null && _running is not null,
        Value = () => _host.UpdateReady is { } ready ? $"{ready} is ready" : _updateSays,
        Act = () =>
        {
            if (_host.UpdateReady is not null) AskUpdate();
            else CheckForUpdate();
        },
    };

    private void AskUpdate() => Ask("Restart to update", $"Salad Launcher closes and comes back as {_host.UpdateReady}", "Restart", _host.RestartToUpdate);

    private async void CheckForUpdate()
    {
        if (_checkingUpdate) { UiSound.Play(UiSound.Kind.Bump); return; }
        _checkingUpdate = true;
        UiSound.Play(UiSound.Kind.Accept);
        Say("Checking");
        var state = await _host.CheckForUpdate(percent => DispatcherQueue.TryEnqueue(() => Say($"Downloading {percent}%")));
        _checkingUpdate = false;
        Say(state switch
        {
            Updater.State.Ready => "",
            Updater.State.UpToDate => "Up to date",
            Updater.State.NotInstalled => "This copy can't update",
            _ => "Could not check",
        });

        void Say(string text)
        {
            _updateSays = text;
            MenuChanged();
        }
    }

    /// <summary>An update is in: its line in the menu, and a small dot on the menu button.</summary>
    internal void UpdateIsReady()
    {
        RefreshBar();
        MenuChanged();
    }

    private ShapeVisual? _updateDot;
    private CompositionColorBrush? _updateDotInk;

    /// <summary>The dot on the menu button while an update is ready: quiet, in the ink of the button's own icon.</summary>
    private void RefreshUpdateDot(bool focused)
    {
        var ready = _host.UpdateReady is not null;
        if (!ready && _updateDot is null) return;
        var button = _barParts[BarItem.Menu];
        if (_updateDot is null)
        {
            var circle = _c.CreateEllipseGeometry();
            circle.Radius = new Vector2(4);
            var shape = _c.CreateSpriteShape(circle);
            shape.FillBrush = _updateDotInk = _c.CreateColorBrush();
            shape.Offset = new Vector2(39, 14);
            _updateDot = _c.CreateShapeVisual();
            _updateDot.Size = new Vector2(52);
            _updateDot.Shapes.Add(shape);
            ElementCompositionPreview.SetElementChildVisual(button, _updateDot);
        }
        _updateDot.IsVisible = ready;
        _updateDotInk!.Color = (focused ? Ink : White).Color;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, ready ? "Quick menu, update ready" : "Quick menu");
    }
}
