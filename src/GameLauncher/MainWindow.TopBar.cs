using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace GameLauncher;

/// <summary>
/// The top bar, built the way Apple builds toolbars:
/// - It is a layer of its own (a heavier frosted material) and the games scroll under it, blurred.
/// - Search rests as a glass circle and grows into a field out of that circle on a spring when pressed (on the
///   press, not the release), and shrinks back into it when left empty. Its room is kept, so nothing else moves.
/// - The picked launcher sits on a thumb that slides to the next one you click.
/// - Motion follows springs that can be redirected mid flight (Spring.cs). A little give when something
///   opens or moves, none when it goes away. Anything the keyboard does happens at once, and so does
///   everything with Windows animations off.
/// </summary>
public sealed partial class MainWindow
{
    // Response (seconds) and damping ratio, as Apple gives them. Opening is like SwiftUI's "snappy": quick, with
    // a hint of overshoot so it lands; closing settles without any; the thumb is a touch quicker.
    private static readonly Spring SearchOpens = new(0.42, 0.8);
    private static readonly Spring SearchCloses = new(0.34, 1);
    private static readonly Spring ThumbSlides = new(0.34, 0.82);

    private bool _searchOpen;
    private bool _searchHovered;
    private CompositionPropertySet? _searchProps;
    private SpringScalar? _searchWidth;
    private Visual? _searchShell;
    private CompositionColorBrush? _searchFill, _searchStroke;

    private CompositionPropertySet? _thumbProps;
    private SpringScalar? _thumbX, _thumbWidth;
    private ShapeVisual? _thumb;
    private CompositionColorBrush? _thumbFill, _thumbStroke;

    private void SetUpTopBar()
    {
        var c = ElementCompositionPreview.GetElementVisual(Ambient).Compositor;

        // Search: one number, its width, draws the capsule behind the box and cuts the box to the same shape.
        _searchProps = c.CreatePropertySet();
        _searchProps.InsertScalar("Width", 34);
        _searchProps.InsertScalar("Height", 34);
        _searchWidth = new SpringScalar(_searchProps, "Width");
        var plate = c.CreateRoundedRectangleGeometry();
        plate.Offset = new Vector2(0.5f); // the 1px stroke stays inside
        Bind(plate, "Size", "Vector2(p.Width - 1, p.Height - 1)", _searchProps);
        Bind(plate, "CornerRadius", "Vector2((p.Height - 1) / 2, (p.Height - 1) / 2)", _searchProps);
        _searchFill = c.CreateColorBrush();
        _searchStroke = c.CreateColorBrush();
        SetElementShape(SearchPlate, plate, _searchFill, _searchStroke);
        var cut = c.CreateRoundedRectangleGeometry();
        Bind(cut, "Size", "Vector2(p.Width, p.Height)", _searchProps);
        Bind(cut, "CornerRadius", "Vector2(p.Height / 2, p.Height / 2)", _searchProps);
        _searchShell = ElementCompositionPreview.GetElementVisual(SearchShell);
        _searchShell.Clip = c.CreateGeometricClip(cut);
        _searchShell.Opacity = 0;

        // The launcher thumb: where it is (X) and how wide (Width) are separate springs, so going from a short
        // name to a long one moves and stretches at once without either waiting on the other.
        _thumbProps = c.CreatePropertySet();
        foreach (var n in new[] { "X", "Y", "Width", "Height" }) _thumbProps.InsertScalar(n, 0);
        _thumbX = new SpringScalar(_thumbProps, "X");
        _thumbWidth = new SpringScalar(_thumbProps, "Width");
        var pill = c.CreateRoundedRectangleGeometry();
        Bind(pill, "Offset", "Vector2(p.X + 0.5, p.Y + 0.5)", _thumbProps);
        Bind(pill, "Size", "Vector2(Max(p.Width - 1, 0), Max(p.Height - 1, 0))", _thumbProps);
        Bind(pill, "CornerRadius", "Vector2((p.Height - 1) / 2, (p.Height - 1) / 2)", _thumbProps);
        _thumbFill = c.CreateColorBrush();
        _thumbStroke = c.CreateColorBrush();
        _thumb = SetElementShape(SegmentThumbHost, pill, _thumbFill, _thumbStroke);
        _thumb.Opacity = 0; // until it has a launcher to sit under

        RefreshTopBarColors();
    }

    private static void Bind(CompositionObject target, string property, string expression, CompositionPropertySet p)
    {
        var e = target.Compositor.CreateExpressionAnimation(expression);
        e.SetReferenceParameter("p", p);
        target.StartAnimation(property, e);
    }

    private static ShapeVisual SetElementShape(UIElement host, CompositionGeometry geometry, CompositionBrush fill, CompositionBrush stroke)
    {
        var c = geometry.Compositor;
        var shape = c.CreateSpriteShape(geometry);
        shape.FillBrush = fill;
        shape.StrokeBrush = stroke;
        shape.StrokeThickness = 1;
        var visual = c.CreateShapeVisual();
        visual.Shapes.Add(shape);
        visual.RelativeSizeAdjustment = Vector2.One;
        ElementCompositionPreview.SetElementChildVisual(host, visual);
        return visual;
    }

    /// <summary>Colors drawn in code come from the same theme dictionaries as the rest (contrast themes too).</summary>
    private void RefreshTopBarColors()
    {
        if (_searchFill is null || _searchStroke is null || _thumbFill is null || _thumbStroke is null) return;
        _searchFill.Color = BarColor(_searchHovered && !_searchOpen ? "SearchPlateHover" : "SearchPlateFill");
        _searchStroke.Color = BarColor(SearchBox.FocusState != FocusState.Unfocused ? "SearchPlateStrokeFocused" : "SearchPlateStroke");
        _thumbFill.Color = BarColor("SegmentThumbFill");
        _thumbStroke.Color = BarColor("SegmentThumbStroke");
    }

    private Color BarColor(string key) =>
        Root.Resources.ThemeDictionaries[_highContrast ? "HighContrast" : "Default"] is ResourceDictionary d
        && d.TryGetValue(key, out var v) && v is SolidColorBrush b ? b.Color : Microsoft.UI.Colors.Transparent;

    private void ColorTo(CompositionColorBrush? brush, Color to, int ms)
    {
        if (brush is null) return;
        brush.StopAnimation("Color");
        if (ms <= 0 || !_animate) { brush.Color = to; return; }
        var a = brush.Compositor.CreateColorKeyFrameAnimation();
        a.InsertKeyFrame(1, to);
        a.Duration = TimeSpan.FromMilliseconds(ms);
        brush.StartAnimation("Color", a);
    }

    /// <summary>True while a key that moves focus or selection is held: what it changes then happens at once.</summary>
    private static bool ByKeyboard()
    {
        foreach (var k in (ReadOnlySpan<VirtualKey>)[VirtualKey.Tab, VirtualKey.Enter, VirtualKey.Space, VirtualKey.Escape,
                     VirtualKey.Left, VirtualKey.Right, VirtualKey.Up, VirtualKey.Down, VirtualKey.Home, VirtualKey.End,
                     VirtualKey.PageUp, VirtualKey.PageDown, VirtualKey.GamepadA, VirtualKey.GamepadB])
            if (InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down)) return true;
        return false;
    }

    // ---------- Search ----------

    private void SearchArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_searchProps is null || _searchWidth is null) return;
        float h = (float)SearchArea.ActualHeight, w = (float)SearchArea.ActualWidth;
        SearchButton.Width = SearchGlyph.Width = h; // a circle at any text size
        var pad = SearchBox.Padding;
        SearchBox.Padding = new Thickness(h + 2, pad.Top, pad.Right, pad.Bottom);
        _searchProps.InsertScalar("Height", h);
        var to = _searchOpen ? w : h;
        if (_searchWidth.Moving) _searchWidth.Go(to, _searchOpen ? SearchOpens : SearchCloses);
        else _searchWidth.Snap(to);
    }

    /// <summary>Grows the circle into the field. The text comes in once the field is a third of the way open.</summary>
    private void OpenSearch(bool animate)
    {
        SearchBox.IsHitTestVisible = SearchBox.IsTabStop = true;
        SearchButton.IsHitTestVisible = SearchButton.IsTabStop = false;
        if (_searchOpen || _searchWidth is null) return;
        _searchOpen = true;
        animate &= _animate;
        var w = (float)SearchArea.ActualWidth;
        if (animate) _searchWidth.Go(w, SearchOpens); else _searchWidth.Snap(w);
        FadeSearchText(1, animate ? 180 : 0, animate ? 70 : 0);
        ColorTo(_searchFill, BarColor("SearchPlateFill"), animate ? 160 : 0);
    }

    /// <summary>Shrinks the field back into the circle; the text leaves first, quickly.</summary>
    private void CloseSearch(bool animate)
    {
        SearchButton.IsHitTestVisible = SearchButton.IsTabStop = true;
        if (!_searchOpen || _searchWidth is null) return;
        _searchOpen = false;
        SearchBox.IsHitTestVisible = SearchBox.IsTabStop = false;
        animate &= _animate;
        var h = (float)SearchArea.ActualHeight;
        if (animate) _searchWidth.Go(h, SearchCloses); else _searchWidth.Snap(h);
        FadeSearchText(0, animate ? 90 : 0, 0);
        ColorTo(_searchFill, BarColor(_searchHovered ? "SearchPlateHover" : "SearchPlateFill"), animate ? 160 : 0);
    }

    private void FadeSearchText(float to, int ms, int delayMs)
    {
        if (_searchShell is null) return;
        _searchShell.StopAnimation("Opacity");
        if (ms <= 0) { _searchShell.Opacity = to; return; }
        var c = _searchShell.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1)));
        a.Duration = TimeSpan.FromMilliseconds(ms);
        a.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        _searchShell.StartAnimation("Opacity", a);
    }

    /// <summary>On the press itself (ClickMode Press), so it starts opening the instant you touch it.</summary>
    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        var byKey = ByKeyboard();
        OpenSearch(animate: !byKey);
        SearchBox.Focus(byKey ? FocusState.Keyboard : FocusState.Pointer);
    }

    private void SearchButton_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _searchHovered = true;
        if (!_searchOpen) ColorTo(_searchFill, BarColor("SearchPlateHover"), 120);
    }

    private void SearchButton_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _searchHovered = false;
        if (!_searchOpen) ColorTo(_searchFill, BarColor("SearchPlateFill"), 180);
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        OpenSearch(animate: false); // already open, except when focus is put here some other way
        ColorTo(_searchStroke, BarColor("SearchPlateStrokeFocused"), 120);
    }

    /// <summary>Left empty, it closes; with a search in it, it stays open so you can see what is filtering.</summary>
    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ColorTo(_searchStroke, BarColor("SearchPlateStroke"), 160);
        // Focus gone to the box's own menu (a right click to paste) is still the box.
        if (FocusManager.GetFocusedElement(SearchBox.XamlRoot) is DependencyObject now && !IsInWindow(now)) return;
        if (SearchBox.Text.Length == 0) CloseSearch(animate: !ByKeyboard());
    }

    private bool IsInWindow(DependencyObject element)
    {
        for (var e = element; e is not null; e = VisualTreeHelper.GetParent(e))
            if (ReferenceEquals(e, Root)) return true;
        return false;
    }

    /// <summary>Text put in or taken out while the box isn't focused (Escape from the grid, a launch).</summary>
    private void SearchTextChanged()
    {
        if (!_searchOpen && SearchBox.Text.Length > 0) OpenSearch(animate: false);
        else if (_searchOpen && SearchBox.Text.Length == 0 && SearchBox.FocusState == FocusState.Unfocused) CloseSearch(animate: false);
    }

    // ---------- Launcher thumb ----------

    private void SourceBar_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceThumb(animate: false);

    /// <summary>After the launcher buttons are made again: once they are laid out, the thumb goes under the picked one.</summary>
    private void PlaceThumbAfterLayout()
    {
        void Once(object? s, object e)
        {
            SourceBar.LayoutUpdated -= Once;
            PlaceThumb(animate: false);
        }
        SourceBar.LayoutUpdated += Once;
    }

    private void PlaceThumb(bool animate)
    {
        if (_thumb is null || _thumbProps is null || _thumbX is null || _thumbWidth is null) return;
        if (SourceBar.SelectedItem is not ListViewItem item || item.ActualWidth <= 0 || SourceGroup.Visibility != Visibility.Visible)
        {
            _thumb.Opacity = 0;
            return;
        }
        var at = item.TransformToVisual(SegmentThumbHost).TransformPoint(default);
        _thumbProps.InsertScalar("Y", (float)at.Y);
        _thumbProps.InsertScalar("Height", (float)item.ActualHeight);
        float x = (float)at.X, w = (float)item.ActualWidth;
        if (animate && _animate && _thumb.Opacity > 0)
        {
            _thumbX.Go(x, ThumbSlides);
            _thumbWidth.Go(w, ThumbSlides);
        }
        else
        {
            _thumbX.Snap(x);
            _thumbWidth.Snap(w);
        }
        _thumb.Opacity = 1;
    }

    // ---------- The games under the bar ----------

    /// <summary>
    /// The games start just under the bar and scroll under it. Their scroll bar starts under it too, and
    /// anything focused from the keyboard (arrow keys, Tab) is scrolled clear of it rather than hiding behind it.
    /// </summary>
    private void TopBarPlate_SizeChanged(object sender, SizeChangedEventArgs e) => FitGridUnderBar();

    private FrameworkElement? _gridScrollBar;

    private void FitGridUnderBar()
    {
        var h = TopBarPlate.ActualHeight;
        if (h <= 0) return;
        var pad = GamesGrid.Padding;
        if (Math.Abs(pad.Top - (h + 20)) > 0.5) GamesGrid.Padding = new Thickness(pad.Left, h + 20, pad.Right, pad.Bottom);
        if (_gridScrollBar is not null) _gridScrollBar.Margin = new Thickness(0, h, 0, 0);
    }

    private void HookGridUnderBar(ScrollViewer scroller)
    {
        _gridScrollBar = FindNamed<FrameworkElement>(scroller, "VerticalScrollBar");
        FitGridUnderBar();
        // The grid's own keyboard scrolling only knows its viewport, which runs under the bar, and it may land
        // after us. So for a moment after a key moves focus into the grid, every time the view settles, anything
        // still under the bar is pulled out, at once (pulling is a no-op once it is clear).
        GamesGrid.GotFocus += (_, e) =>
        {
            if (e.OriginalSource is not FrameworkElement { FocusState: FocusState.Keyboard } focused) return;
            _pullOut = focused;
            _pullUntil = Environment.TickCount64 + 500;
            ClearOfBar();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ClearOfBar);
        };
        scroller.ViewChanged += (_, a) =>
        {
            if (!a.IsIntermediate) ClearOfBar();
        };
    }

    private FrameworkElement? _pullOut;
    private long _pullUntil;

    private void ClearOfBar()
    {
        if (_pullOut is not { } focused || Environment.TickCount64 > _pullUntil) { _pullOut = null; return; }
        if (_gridScroller is null || focused.XamlRoot is null) return;
        var top = focused.TransformToVisual(_gridScroller).TransformPoint(default).Y;
        var clear = TopBarPlate.ActualHeight + 12;
        if (top < clear) _gridScroller.ChangeView(null, Math.Max(0, _gridScroller.VerticalOffset - (clear - top)), null, disableAnimation: true);
    }

    /// <summary>
    /// A grid's own scroller, found by its name in the grid's template. In the fast (trimmed) build a part
    /// of a built-in template can come back typed only as a plain element, so a type test alone misses it;
    /// then the same object is asked for its scroller face directly.
    /// </summary>
    internal static ScrollViewer? ScrollerOf(GridView grid)
    {
        if (FindNamed<FrameworkElement>(grid, "ScrollViewer") is not { } part) return null;
        if (part is ScrollViewer typed) return typed;
        try
        {
            var scroller = ScrollViewer.FromAbi(((WinRT.IWinRTObject)part).NativeObject.ThisPtr);
            App.Note($"grid scroller came back as {part.GetType().Name}, recovered: {scroller is not null}");
            return scroller;
        }
        catch (Exception ex)
        {
            App.Note($"grid scroller came back as {part.GetType().Name}, not recovered: {ex.Message}");
            return null;
        }
    }

    private static T? FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && t.Name == name) return t;
            if (FindNamed<T>(child, name) is { } found) return found;
        }
        return null;
    }
}
