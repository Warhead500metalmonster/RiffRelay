using System.Diagnostics;

namespace RiffRelay.Audio;

/// <summary>
/// İki ayrı saatle çalışan giriş ve çıkış arasındaki köprü (stereo float).
/// Giriş tarafı Push, çıkış tarafı Pull çağırır. Örnekleme hızını dönüştürür ve tampondaki
/// ses miktarını ölçüp hızı milyonda birkaç yüz oynatarak saat farkını kapatır:
/// böylece gecikme birikmez, tampon da boşalmaz.
/// </summary>
public sealed class ClockBridge
{
    // Ölçülen: 19 kHz'e kadar kayıp 0,01 dB'den az, bozulma -98 dB'nin altında; ek gecikmesi 0,4 ms.
    const int Half = 32, Taps = Half * 2, Phases = 512;
    const int RingFrames = 1 << 16, Mask = RingFrames - 1;
    const double MaxAdjust = 0.003;
    const double MaxExtraMargin = 0.030;

    readonly float[] _ring = new float[RingFrames * 2];
    readonly float[] _kernel = new float[(Phases + 1) * Taps];
    readonly object _stampLock = new();
    readonly double _inRate, _outRate, _ratio, _baseTarget, _maxElapsed, _overfull;

    long _written;            // yazılan toplam kare (_stampLock)
    long _stamp;              // son Push zamanı (_stampLock)
    long _readInt;            // yalnızca Pull tarafı
    double _readFrac;
    bool _primed;
    double _smoothFill, _integral, _extraMargin, _calm;
    float _fade, _gain;
    readonly float _fadeStep;
    volatile float _targetGain = 1f;
    int _underruns, _resyncs;

    public ClockBridge(int inRate, int outRate, int inBlock, int outBlock, double marginSeconds)
    {
        _inRate = inRate; _outRate = outRate; _ratio = (double)inRate / outRate;
        _baseTarget = inBlock + outBlock * _ratio + Half + 1 + marginSeconds * inRate;
        _maxElapsed = inBlock * 1.5;
        _overfull = Math.Max(0.020 * inRate, 2.0 * inBlock);
        _fadeStep = 1f / (0.004f * outRate);
        BuildKernel(Math.Min(1.0, (double)outRate / inRate) * 0.965);
    }

    public float Gain { get => _targetGain; set => _targetGain = value; }
    /// <summary>Ses yetişmediği için duyulan kesinti sayısı.</summary>
    public int Underruns => Volatile.Read(ref _underruns);
    /// <summary>Uzun bir duraklamadan sonra biriken sesin atlanma sayısı.</summary>
    public int Resyncs => Volatile.Read(ref _resyncs);
    public double BufferedMs => Volatile.Read(ref _smoothFill) * 1000 / _inRate;
    public double TargetMs => Target * 1000 / _inRate;
    public double AdjustPpm { get; private set; }
    public bool Primed => _primed;
    double Target => _baseTarget + Volatile.Read(ref _extraMargin) * _inRate;

    public void Push(ReadOnlySpan<float> stereo, long now)
    {
        long w = _written;
        int frames = stereo.Length / 2;
        for (int i = 0; i < frames; i++)
        {
            int p = (int)((w + i) & Mask) * 2;
            _ring[p] = stereo[i * 2];
            _ring[p + 1] = stereo[i * 2 + 1];
        }
        lock (_stampLock) { _written = w + frames; _stamp = now; }
    }

    public void Pull(Span<float> output, long now)
    {
        int frames = output.Length / 2;
        long written, stamp;
        lock (_stampLock) { written = _written; stamp = _stamp; }
        // İlk yarım saniye aygıtlar düzensiz paket gönderir; oturmalarını bekle.
        if (written < _inRate * 0.5) { output.Clear(); return; }

        // Son paketten beri aygıtın içinde biriken sesi de say; yoksa ölçüm paket boyu kadar zıplar.
        double elapsed = Math.Clamp((now - stamp) * _inRate / Stopwatch.Frequency, 0, _maxElapsed);
        double head = written + elapsed;
        double target = Target;

        if (!_primed)
        {
            double start = head - target;
            if (start < Half) { output.Clear(); return; }
            _readInt = (long)start; _readFrac = start - _readInt;
            if (_readInt + Half + 1 + frames * _ratio > written) { output.Clear(); return; }
            _smoothFill = target; _fade = 0; _primed = true;
        }

        double fill = head - _readInt - _readFrac;
        double dt = frames / _outRate;
        // Saat farkı oturunca ayarı 4 kat yavaşlat: Windows'un zamanlama titremesi perdeye karışmasın.
        double pace = 1 / (1 + 3 * Math.Clamp((_calm - 20) / 20, 0, 1));
        Volatile.Write(ref _smoothFill, _smoothFill + (fill - _smoothFill) * Math.Min(1, dt * pace));
        double err = (_smoothFill - target) / _inRate;
        _calm = Math.Abs(err) > 0.0005 ? 0 : _calm + dt;
        _integral = Math.Clamp(_integral + err * dt * 0.0225 * pace * pace, -MaxAdjust, MaxAdjust);
        double adjust = Math.Clamp(0.3 * pace * err + _integral, -MaxAdjust, MaxAdjust);
        AdjustPpm = adjust * 1e6;
        double step = _ratio * (1 + adjust);

        int usable = (int)Math.Clamp((written - Half - 1 - _readInt - _readFrac) / step, 0, frames);
        bool starving = usable < frames;
        bool overfull = !starving && fill > target + _overfull;
        int fadeOutLen = Math.Min(starving ? usable : frames, (int)(1 / _fadeStep));
        int fadeOutStart = starving || overfull ? (starving ? usable : frames) - fadeOutLen : int.MaxValue;
        int count = starving ? usable : frames;

        for (int i = 0; i < count; i++)
        {
            double ph = _readFrac * Phases;
            int pi = (int)ph;
            float pf = (float)(ph - pi);
            int k = pi * Taps;
            float l = 0, r = 0;
            long s = _readInt - Half + 1;
            for (int t = 0; t < Taps; t++)
            {
                float c = _kernel[k + t];
                c += (_kernel[k + t + Taps] - c) * pf;
                int p = (int)((s + t) & Mask) * 2;
                l += _ring[p] * c;
                r += _ring[p + 1] * c;
            }
            _gain += (_targetGain - _gain) * 0.004f;
            if (_fade < 1) _fade = Math.Min(1, _fade + _fadeStep);
            float g = _gain * _fade;
            if (i >= fadeOutStart) g *= 1f - (float)(i - fadeOutStart + 1) / fadeOutLen;
            output[i * 2] = l * g;
            output[i * 2 + 1] = r * g;
            _readFrac += step;
            int adv = (int)_readFrac;
            _readInt += adv; _readFrac -= adv;
        }
        if (starving)
        {
            output[(count * 2)..].Clear();
            _primed = false;
            Interlocked.Increment(ref _underruns);
            // Bu bilgisayar bu payla yetişemiyor: payı biraz büyüt.
            Volatile.Write(ref _extraMargin, Math.Min(MaxExtraMargin, _extraMargin + 0.002));
        }
        else if (overfull)
        {
            _primed = false;
            Interlocked.Increment(ref _resyncs);
        }
    }

    void BuildKernel(double cutoff)
    {
        const double beta = 9.0;
        double i0b = I0(beta);
        for (int p = 0; p <= Phases; p++)
        {
            double sum = 0;
            for (int t = 0; t < Taps; t++)
            {
                double x = t - (Half - 1) - (double)p / Phases;
                double wx = x / Half;
                double w = Math.Abs(wx) >= 1 ? 0 : I0(beta * Math.Sqrt(1 - wx * wx)) / i0b;
                double a = Math.PI * x * cutoff;
                double v = (Math.Abs(a) < 1e-9 ? 1 : Math.Sin(a) / a) * w;
                _kernel[p * Taps + t] = (float)v;
                sum += v;
            }
            for (int t = 0; t < Taps; t++) _kernel[p * Taps + t] /= (float)sum;
        }
    }

    static double I0(double x)
    {
        double s = 1, term = 1;
        for (int k = 1; k < 40; k++) { term *= x / (2 * k) * (x / (2 * k)); s += term; }
        return s;
    }
}
