using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace GameLauncher;

/// <summary>
/// A long page of cells (rows or cards) under one white ring, for the controller. Like the row of games on Home, the ring keeps
/// to the middle and the page glides under it, on springs the compositor plays, so holding a direction flows instead of
/// stepping. Only the cells in sight, and those it passes on the way, are ever made; they are used again further on, so a list
/// of 700 costs what a list of 20 does.
/// </summary>
public sealed partial class ConsoleView
{
    private sealed class GlideList
    {
        /// <summary>A place on the page. Cells of one kind look alike and take turns; the ring goes <paramref name="Out"/> around it.</summary>
        public readonly record struct Cell(Rect Place, int Kind, double Out);

        /// <summary>One made cell: <paramref name="Fill"/> makes it show another number.</summary>
        public sealed record Made(int Kind, FrameworkElement Element, Action<int> Fill) { public int Index { get; set; } = -1; }

        private const double View = 1080, Ahead = 240; // cells this far out of sight are made already, their pictures on the way
        private readonly ConsoleView _on;
        private readonly Func<int, Made> _make;
        private readonly List<Made> _made = [];
        private readonly Border _ring;
        private readonly SpringScalar _offset, _ringX, _ringY;
        private List<Cell> _cells = [];
        private double _height;

        /// <summary>What moves. Anything of the page's own that goes along (a title, a label) can be put in it.</summary>
        public Canvas Content { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        public int Index { get; private set; }
        /// <summary>A click on a cell, once the ring is on it.</summary>
        public Action? Clicked { get; init; }

        public GlideList(ConsoleView on, Func<int, Made> make)
        {
            (_on, _make) = (on, make);
            _ring = new Border { BorderThickness = new Thickness(3), BorderBrush = White, CornerRadius = new CornerRadius(22), Background = RingFill, IsHitTestVisible = false };
            Content.Children.Add(_ring);
            var props = on._c.CreatePropertySet();
            foreach (var name in new[] { "O", "X", "Y" }) props.InsertScalar(name, 0);
            (_offset, _ringX, _ringY) = (new(props, "O"), new(props, "X"), new(props, "Y"));
            Follow(Content, "Vector3(0, -p.O, 0)");
            Follow(_ring, "Vector3(p.X, p.Y, 0)");

            void Follow(UIElement element, string place)
            {
                var follow = on._c.CreateExpressionAnimation(place);
                follow.SetReferenceParameter("p", props);
                follow.Target = "Translation";
                element.StartAnimation(follow);
            }
        }

        /// <summary>What there is to show, from the top. <paramref name="height"/> is how tall the page is.</summary>
        public void Set(List<Cell> cells, double height, int index)
        {
            (_cells, _height) = (cells, height);
            foreach (var made in _made) made.Index = -1;
            _ring.Visibility = cells.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Select(index, instant: true);
        }

        /// <summary>The cells in sight again, for something about them that is known only now.</summary>
        public void Refill()
        {
            foreach (var made in _made) if (made.Index >= 0) made.Fill(made.Index);
        }

        public void Select(int index, bool instant = false)
        {
            if (_cells.Count == 0) { Index = 0; Make(); return; }
            Index = Math.Clamp(index, 0, _cells.Count - 1);
            var (place, _, around) = _cells[Index];
            var (width, height) = (place.Width + around * 2, place.Height + around * 2);
            var same = _ring.Width == width && _ring.Height == height; // onto another kind of cell it just goes, as in the library
            (_ring.Width, _ring.Height, _ring.CornerRadius) = (width, height, new CornerRadius(20 + around));
            instant |= !_on.Animate;
            Go(_ringX, place.X - around, instant || !same);
            Go(_ringY, place.Y - around, instant || !same);
            ScrollTo(place.Y + place.Height / 2 - View / 2, instant);
        }

        /// <summary>The mouse wheel: the page moves, the ring stays where it is on it.</summary>
        public void Wheel(int delta) => ScrollTo(_offset.Target - delta * 1.8, !_on.Animate);

        private void ScrollTo(double top, bool instant)
        {
            // On whole pixels of the screen, so the words are sharp where it comes to rest.
            var scale = _on.ActualHeight > 0 && _on.XamlRoot is { } root ? _on.ActualHeight * root.RasterizationScale / 1080 : 1;
            Go(_offset, Math.Round(Math.Clamp(top, 0, Math.Max(0, _height - View)) * scale) / scale, instant);
            Make();
        }

        private static void Go(SpringScalar what, double to, bool instant)
        {
            if (instant) what.Snap((float)to);
            else if (what.Target != (float)to) what.Go((float)to, SlideSpring);
        }

        /// <summary>Every cell between here and where it is going is there, and full.</summary>
        private void Make()
        {
            var now = _offset.Now().Value;
            var (top, bottom) = (Math.Min(now, _offset.Target) - Ahead, Math.Max(now, _offset.Target) + View + Ahead);
            bool Seen(int i) => i < _cells.Count && _cells[i].Place.Top < bottom && _cells[i].Place.Bottom > top;
            foreach (var made in _made) if (made.Index >= 0 && !Seen(made.Index)) made.Index = -1;
            var there = _made.Where(m => m.Index >= 0).Select(m => m.Index).ToHashSet();
            for (var i = 0; i < _cells.Count; i++)
            {
                if (!Seen(i) || there.Contains(i)) continue;
                var (place, kind, _) = _cells[i];
                if (_made.Find(m => m.Index < 0 && m.Kind == kind) is not { } free)
                {
                    _made.Add(free = _make(kind));
                    Content.Children.Add(free.Element);
                    free.Element.Tapped += (_, e) =>
                    {
                        e.Handled = true;
                        if (free.Index < 0) return;
                        Select(free.Index);
                        _on.Focus(FocusState.Programmatic);
                        Clicked?.Invoke();
                    };
                }
                free.Index = i;
                (free.Element.Width, free.Element.Height) = (place.Width, place.Height);
                Canvas.SetLeft(free.Element, place.X);
                Canvas.SetTop(free.Element, place.Y);
                free.Fill(i);
                free.Element.Visibility = Visibility.Visible;
            }
            foreach (var made in _made) if (made.Index < 0) made.Element.Visibility = Visibility.Collapsed;
        }

        // ---------- Moving ----------

        /// <summary>A direction, or a page at a time with the bumpers and the triggers. False if there is nothing that way.</summary>
        public bool Move(Pad pad)
        {
            if (_cells.Count == 0) return false;
            var at = _cells[Index].Place;
            var next = pad switch
            {
                Pad.Left => Index > 0 && _cells[Index - 1].Place.Y == at.Y ? Index - 1 : -1,
                Pad.Right => Index + 1 < _cells.Count && _cells[Index + 1].Place.Y == at.Y ? Index + 1 : -1,
                Pad.Up => Nearest(at.Y - 1, up: true),
                Pad.Down => Nearest(at.Bottom + 1, up: false),
                Pad.LB or Pad.LT => Leap(at.Y - 720),
                Pad.RB or Pad.RT => Leap(at.Y + 720),
                _ => -1,
            };
            if (next < 0 || next == Index) return false;
            Select(next);
            return true;

            // The closest line above or below, and on it the cell most in line with this one.
            int Nearest(double edge, bool up)
            {
                var best = -1;
                (double Down, double Across) least = (double.MaxValue, 0);
                for (var i = 0; i < _cells.Count; i++)
                {
                    var p = _cells[i].Place;
                    var down = up ? edge - p.Bottom : p.Top - edge;
                    if (down < -1) continue;
                    var distance = (down, Across(p));
                    if (best >= 0 && distance.CompareTo(least) >= 0) continue;
                    (best, least) = (i, distance);
                }
                return best;
            }

            int Leap(double to)
            {
                var best = Index;
                for (var i = 0; i < _cells.Count; i++)
                    if ((Math.Abs(_cells[i].Place.Y - to), Across(_cells[i].Place)).CompareTo((Math.Abs(_cells[best].Place.Y - to), Across(_cells[best].Place))) < 0) best = i;
                return best;
            }

            double Across(Rect p) => Math.Abs(p.X + p.Width / 2 - at.X - at.Width / 2);
        }
    }

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush RingFill = new(Windows.UI.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
}
