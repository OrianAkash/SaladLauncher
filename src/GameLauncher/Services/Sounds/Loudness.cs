namespace GameLauncher.Services.Sounds;

/// <summary>
/// How loud a sound is to the ear, as broadcasters and streaming services measure it (ITU-R BS.1770, in LUFS): highs
/// count more and deep bass less than on a level meter.
/// </summary>
internal sealed class Loudness
{
    private readonly double[] _shelf, _pass;
    private readonly double[] _state = new double[8]; // two filters, two sides, two each

    public Loudness(int rate)
    {
        // The two filters of the standard, for any sample rate: a high shelf for the head, and less bass.
        var k = Math.Tan(Math.PI * 1681.974450955533 / rate);
        const double q = 0.7071752369554196, high = 1.584864701130855, middle = 1.2587209302325617;
        var a = 1 + k / q + k * k;
        _shelf = [(high + middle * k / q + k * k) / a, 2 * (k * k - high) / a, (high - middle * k / q + k * k) / a, 2 * (k * k - 1) / a, (1 - k / q + k * k) / a];
        k = Math.Tan(Math.PI * 38.13547087602444 / rate);
        const double q2 = 0.5003270373238773;
        a = 1 + k / q2 + k * k;
        _pass = [1, -2, 1, 2 * (k * k - 1) / a, (1 - k / q2 + k * k) / a];
    }

    /// <summary>The energy of the next bit of a sound (left, right, left...). Call it with one after the other.</summary>
    public double Energy(ReadOnlySpan<float> stereo)
    {
        double sum = 0;
        for (var i = 0; i + 1 < stereo.Length; i += 2)
        {
            double left = Filter(_pass, 4, Filter(_shelf, 0, stereo[i])), right = Filter(_pass, 6, Filter(_shelf, 2, stereo[i + 1]));
            sum += left * left + right * right;
        }
        return sum / Math.Max(1, stereo.Length / 2);
    }

    private double Filter(double[] f, int at, double x)
    {
        var y = f[0] * x + _state[at];
        _state[at] = f[1] * x - f[3] * y + _state[at + 1];
        _state[at + 1] = f[2] * x - f[4] * y;
        return y;
    }

    public static double Lufs(double energy) => -0.691 + 10 * Math.Log10(energy + 1e-12);

    /// <summary>How loud the whole is, from the energy of every tenth of a second, without silence and passages much
    /// quieter than the rest. Minus infinity when it is all silence.</summary>
    public static double Whole(IReadOnlyList<double> tenths)
    {
        var blocks = new List<double>();
        for (var i = 0; i + 4 <= tenths.Count; i++) blocks.Add((tenths[i] + tenths[i + 1] + tenths[i + 2] + tenths[i + 3]) / 4);
        blocks.RemoveAll(b => Lufs(b) < -70);
        if (blocks.Count == 0) return double.NegativeInfinity;
        var gate = Lufs(blocks.Average()) - 10;
        return Lufs(blocks.Where(b => Lufs(b) > gate).Average());
    }
}
