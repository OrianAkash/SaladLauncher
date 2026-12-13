using System.Diagnostics;
using Microsoft.UI.Composition;

namespace GameLauncher;

/// <summary>
/// A spring described the way Apple describes them (SwiftUI, "Designing Fluid Interfaces"): <see cref="Response"/>
/// is how quickly it gets there, in seconds (the period of the undamped spring), and <see cref="Damping"/> is the
/// damping ratio: 1 settles without overshoot, lower values overshoot a little and come back.
/// </summary>
internal readonly record struct Spring(double Response, double Damping)
{
    /// <summary>Distance from the target and speed after <paramref name="t"/> seconds, starting at
    /// <paramref name="x0"/> from it with speed <paramref name="v0"/> (units per second).</summary>
    public (double X, double V) At(double x0, double v0, double t)
    {
        var w0 = 2 * Math.PI / Response;
        var a = Damping * w0;
        var decay = Math.Exp(-a * t);
        if (Damping >= 1)
        {
            var b = v0 + a * x0;
            return (decay * (x0 + b * t), decay * (v0 - a * b * t));
        }
        var wd = w0 * Math.Sqrt(1 - Damping * Damping);
        var (sin, cos) = Math.SinCos(wd * t);
        return (decay * (x0 * cos + (v0 + a * x0) / wd * sin),
                decay * (v0 * cos - (a * v0 + w0 * w0 * x0) / wd * sin));
    }

    /// <summary>When it has come to rest: under a quarter pixel away and barely moving.</summary>
    public double SettleTime(double x0, double v0)
    {
        // The spring's energy (v² + w0²x²) only ever goes down. Once it is below both limits, every later moment
        // is at rest too, so the search stops there instead of running on to 3 seconds: the same answer, found in
        // a tenth of the steps (this runs on every mouse move while the swell follows the mouse).
        var w0 = 2 * Math.PI / Response;
        var calm = Math.Min(w0 * w0 * 0.25 * 0.25, 6.0 * 6.0);
        double last = 0;
        for (var t = 0.0; t <= 3; t += 1 / 240.0)
        {
            var (x, v) = At(x0, v0, t);
            if (Math.Abs(x) >= 0.25 || Math.Abs(v) >= 6) last = t;
            else if (v * v + w0 * w0 * x * x < calm) break;
        }
        return last == 0 ? 0 : last + 1 / 240.0;
    }
}

/// <summary>
/// One number on a composition property set, moved by springs the compositor plays (as key frames worked out
/// here, so they run off the UI thread). A new target picks up from where the number is and how fast it is
/// going, so a spring can be redirected mid flight without a jump or a sudden stop.
/// </summary>
internal sealed class SpringScalar(CompositionPropertySet set, string name)
{
    private static CompositionEasingFunction? s_linear;
    private Spring _spring;
    private double _x0, _v0, _duration;
    private long _start;
    private bool _running;

    public float Target { get; private set; }

    public bool Moving => _running && Elapsed < _duration;

    private double Elapsed => Stopwatch.GetElapsedTime(_start).TotalSeconds;

    /// <summary>Where the number is now and how fast it is going.</summary>
    public (double Value, double Velocity) Now()
    {
        if (!Moving) return (Target, 0);
        var (x, v) = _spring.At(_x0, _v0, Elapsed);
        return (Target + x, v);
    }

    public void Snap(float value)
    {
        set.StopAnimation(name);
        set.InsertScalar(name, value);
        Target = value;
        _running = false;
    }

    public void Go(float to, Spring spring)
    {
        var (value, velocity) = Now();
        _x0 = value - to;
        _v0 = velocity;
        _spring = spring;
        Target = to;
        _duration = spring.SettleTime(_x0, _v0);
        if (_duration <= 0) { Snap(to); return; }

        var c = set.Compositor;
        s_linear ??= c.CreateLinearEasingFunction();
        var frames = c.CreateScalarKeyFrameAnimation();
        frames.Duration = TimeSpan.FromSeconds(_duration);
        frames.InsertKeyFrame(0, (float)value, s_linear);
        var steps = (int)Math.Ceiling(_duration * 60); // a key frame per display frame
        for (var i = 1; i < steps; i++)
        {
            var t = _duration * i / steps;
            frames.InsertKeyFrame((float)i / steps, (float)(to + _spring.At(_x0, _v0, t).X), s_linear);
        }
        frames.InsertKeyFrame(1, to, s_linear);
        set.StartAnimation(name, frames);
        _start = Stopwatch.GetTimestamp();
        _running = true;
    }
}
