using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GameLauncher;

/// <summary>
/// Frosted glass behind the whole window: the desktop shows through, blurred, under a dark tint strong
/// enough that white text stays readable on a bright wallpaper. It stays frosted when the window loses
/// focus (Windows' default would flip it to a flat color). The compositor draws it, so it costs the app
/// nothing per frame.
/// </summary>
internal sealed partial class FrostedBackdrop : SystemBackdrop
{
    /// <summary>The flat color used when Windows' "Transparency effects" setting is off.</summary>
    public static readonly Color Solid = Color.FromArgb(0xFF, 0x17, 0x18, 0x1C);

    /// <summary>The glass's dark tint: what content fades into at the top edge of the grid.</summary>
    public static readonly Color Tint = Color.FromArgb(0xFF, 0x0E, 0x10, 0x14);

    private DesktopAcrylicController? _acrylic;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        _acrylic = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
            TintColor = Tint,
            TintOpacity = 0.58f,
            LuminosityOpacity = 0.75f,
            FallbackColor = Solid,
        };
        _acrylic.AddSystemBackdropTarget(target);
        _acrylic.SetSystemBackdropConfiguration(new SystemBackdropConfiguration
        {
            IsInputActive = true,
            Theme = SystemBackdropTheme.Dark,
        });
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        _acrylic?.RemoveSystemBackdropTarget(target);
        _acrylic?.Dispose();
        _acrylic = null;
    }
}
