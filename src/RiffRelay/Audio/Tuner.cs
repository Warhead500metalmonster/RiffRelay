namespace RiffRelay.Audio;

/// <summary>Son gelen sesi (mono) akort aleti için saklar. Ses iş parçacığını bekletmez.</summary>
public sealed class MonoTap
{
    const int Size = 1 << 16, Mask = Size - 1;
    readonly float[] _buf = new float[Size];
    long _written;

    public void Push(ReadOnlySpan<float> stereo)
    {
        long w = _written;
        for (int i = 0; i + 1 < stereo.Length; i += 2) _buf[(int)(w++ & Mask)] = (stereo[i] + stereo[i + 1]) * 0.5f;
        Volatile.Write(ref _written, w);
    }

    public bool CopyLatest(Span<float> dest)
    {
        long w = Volatile.Read(ref _written);
        if (w < dest.Length) return false;
        long s = w - dest.Length;
        for (int i = 0; i < dest.Length; i++) dest[i] = _buf[(int)((s + i) & Mask)];
        return true;
    }
}

public readonly record struct Note(string Name, int Octave, double Cents, double Hz)
{
    static readonly string[] Names = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];

    public static Note FromHz(double hz, double a4)
    {
        double midi = 69 + 12 * Math.Log2(hz / a4);
        int n = (int)Math.Round(midi);
        return new(Names[((n % 12) + 12) % 12], n / 12 - 1, (midi - n) * 100, hz);
    }
}

/// <summary>YIN yöntemiyle tek sesin frekansını bulur (38–1100 Hz).</summary>
public static class PitchDetector
{
    const int Window = 3072;
    const double MinHz = 38, MaxHz = 1100;

    static int Divider(int rate) => rate > 50000 ? 2 : 1;
    public static int SamplesNeeded(int rate) { int d = Divider(rate); return (Window + (int)(rate / d / MinHz) + 4) * d; }

    /// <returns>Hz; ses yoksa ya da net bir nota duyulmuyorsa null.</returns>
    public static double? Detect(ReadOnlySpan<float> input, int rate)
    {
        int div = Divider(rate);
        float[] x;
        if (div == 1) x = input.ToArray();
        else
        {
            x = new float[input.Length / 2];
            for (int i = 0; i < x.Length; i++) x[i] = (input[i * 2] + input[i * 2 + 1]) * 0.5f;
        }
        double sr = (double)rate / div;
        int maxLag = Math.Min((int)(sr / MinHz), x.Length - Window - 2);
        int minLag = (int)(sr / MaxHz);

        float mean = 0;
        foreach (var v in x) mean += v;
        mean /= x.Length;
        double e = 0;
        for (int i = 0; i < x.Length; i++) { x[i] -= mean; e += x[i] * x[i]; }
        if (Math.Sqrt(e / x.Length) < 0.0008) return null; // ~ -62 dB

        var d = new double[maxLag + 2];
        var a = x.AsSpan(0, Window);
        for (int lag = 1; lag < d.Length; lag++)
        {
            float dist = System.Numerics.Tensors.TensorPrimitives.Distance(a, x.AsSpan(lag, Window));
            d[lag] = (double)dist * dist;
        }
        double sum = 0;
        var c = new double[d.Length];
        c[0] = 1;
        for (int lag = 1; lag < d.Length; lag++) { sum += d[lag]; c[lag] = sum > 0 ? d[lag] * lag / sum : 1; }

        int best = -1;
        for (int lag = minLag; lag < maxLag; lag++)
            if (c[lag] < 0.15)
            {
                while (lag + 1 < maxLag && c[lag + 1] < c[lag]) lag++;
                best = lag; break;
            }
        if (best < 0) return null;

        // Periyodun katlarına bakarak hassasiyeti artır (ince tellerde önemli).
        double t = Refine(d, best);
        int mult = 1;
        while (t * 2 + 3 < maxLag)
        {
            int guess = (int)Math.Round(t * 2), lo = guess - 2, m = lo;
            for (int k = lo; k <= guess + 2; k++) if (d[k] < d[m]) m = k;
            if (c[m] > 0.25) break;
            t = Refine(d, m); mult *= 2;
        }
        return sr * mult / t;
    }

    static double Refine(double[] d, int i)
    {
        if (i < 1 || i + 1 >= d.Length) return i;
        double den = d[i - 1] - 2 * d[i] + d[i + 1];
        return den <= 0 ? i : i + Math.Clamp(0.5 * (d[i - 1] - d[i + 1]) / den, -0.5, 0.5);
    }
}
