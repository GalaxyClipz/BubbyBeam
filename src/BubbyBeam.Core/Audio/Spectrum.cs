namespace BubbyBeam.Core.Audio;

/// <summary>Loudness of the music right now, each 0..1 (smoothed). Beat is 1 just after a bass hit and decays.</summary>
public readonly record struct AudioLevels(double Level, double Bass, double Mid, double Treble, double Beat);

/// <summary>
/// Turns raw audio samples into smoothed levels for music-reactive lights and effects.
/// Pure maths (radix-2 FFT), fed by the PC's audio loopback in the app; tested with generated tones.
/// Nothing is recorded or stored: each block is analysed and dropped.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int Size = 1024;
    private readonly double[] _buf = new double[Size];
    private int _fill;
    private readonly double[] _re = new double[Size], _im = new double[Size];
    private double _level, _bass, _mid, _treble, _beat, _bassAvg = 0.05;
    private readonly int _sampleRate;

    public SpectrumAnalyzer(int sampleRate) { _sampleRate = sampleRate > 0 ? sampleRate : 48000; }

    public AudioLevels Levels => new(_level, _bass, _mid, _treble, _beat);

    /// <summary>Adds mono samples (−1..1). Returns true when at least one new analysis finished.</summary>
    public bool Add(ReadOnlySpan<float> mono)
    {
        bool any = false;
        foreach (var s in mono)
        {
            _buf[_fill++] = float.IsFinite(s) ? s : 0;
            if (_fill == Size)
            {
                Analyze();
                Array.Copy(_buf, Size / 2, _buf, 0, Size / 2);   // 50 % overlap
                _fill = Size / 2;
                any = true;
            }
        }
        return any;
    }

    /// <summary>Lets the levels fall back towards zero when no audio arrives (paused music).</summary>
    public void Decay(double factor = 0.85)
    {
        _level *= factor; _bass *= factor; _mid *= factor; _treble *= factor; _beat *= factor;
    }

    private void Analyze()
    {
        double rms = 0;
        for (int i = 0; i < Size; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1));      // Hann window
            _re[i] = _buf[i] * w; _im[i] = 0;
            rms += _buf[i] * _buf[i];
        }
        rms = Math.Sqrt(rms / Size);
        Fft(_re, _im);
        double hz = (double)_sampleRate / Size;
        double Band(double lo, double hi)
        {
            int a = Math.Max(1, (int)(lo / hz)), b = Math.Min(Size / 2 - 1, Math.Max(a, (int)(hi / hz)));
            double peak = 0;
            for (int k = a; k <= b; k++) peak = Math.Max(peak, Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]));
            return peak / (Size / 4.0);   // a full-scale sine ≈ 1
        }
        // Decibels mapped to 0..1 (−54 dB → 0, −6 dB → 1).
        static double Db(double v) => Math.Clamp((20 * Math.Log10(Math.Max(v, 1e-6)) + 54) / 48, 0, 1);
        double bass = Db(Band(30, 160)), mid = Db(Band(300, 2000)), treble = Db(Band(4000, 12000)), level = Db(rms * 1.414);
        // Fast attack, slower release.
        static double Follow(double cur, double target) => target > cur ? cur + (target - cur) * 0.6 : cur + (target - cur) * 0.15;
        _level = Follow(_level, level); _bass = Follow(_bass, bass); _mid = Follow(_mid, mid); _treble = Follow(_treble, treble);
        // Beat: bass clearly above its running average.
        if (bass > _bassAvg * 1.25 + 0.08 && bass > 0.3) _beat = 1; else _beat *= 0.82;
        _bassAvg = _bassAvg * 0.95 + bass * 0.05;
    }

    /// <summary>In-place iterative radix-2 FFT (length must be a power of two).</summary>
    public static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti; re[a] += tr; im[a] += ti;
                    double nr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = nr;
                }
            }
        }
    }
}
