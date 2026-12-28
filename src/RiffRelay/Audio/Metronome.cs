using System.Runtime.InteropServices;
using NAudio.Wave;

namespace RiffRelay.Audio;

/// <summary>Bir ölçülük davul ritmi. Her karakter bir adım: x vuruş, o hafif vuruş, nokta sessiz.</summary>
public sealed record Groove(string Name, int StepsPerBeat, string Kick, string Snare, string Hat, string Open)
{
    public const int Beats = 4;
    /// <summary>İlki düz metronom.</summary>
    public static readonly Groove?[] All =
    [
        null,
        new("Rock", 4,   "x.......x.x.....", "....x.......x...", "x.x.x.x.x.x.x.x.", "................"),
        new("Blues", 3,  "x.....x..x..",     "...x.....x..",     "x.xx.xx.xx.x",     "............"),
        new("Metal", 4,  "x.xxx.xxx.xxx.xx", "....x.......x...", "x...x...x...x...", "................"),
        new("Punk", 4,   "x.....x.x.x...x.", "..x...x...x...x.", "x.x.x.x.x.x.x.x.", "................"),
        new("Funk", 4,   "x..x..x...x..x..", "....x..o.o..x..o", "xoxoxoxoxoxoxo..", "..............x."),
        new("Balad", 4,  "x.........x.....", "....x.......x...", "x.o.x.o.x.o.x.o.", "................"),
        new("Yarım tempo", 4, "x.....x.........", "........x.......", "x...x...x...x...", "..............x."),
    ];
}

/// <summary>
/// Metronom ve davul. Gitar çalışırken onunla aynı saatte üretilir (döngüyle hiç kaymaz);
/// gitar durmuşken kendi çıkış akışından çalar.
/// </summary>
public sealed class Metronome : IWaveProvider
{
    const int Rate = 48000, Accent = 0, Tick = 1, Kick = 2, Snare = 3, Hat = 4, Open = 5, Voices = 6;
    float[][] _bank = [];
    int _bankRate;
    readonly int[] _at = [int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue];
    readonly float[] _vel = new float[Voices];
    double _phase = 1; // ilk karede hemen vur
    int _step = -1;
    Groove? _cur;
    bool _started;
    float _peak;
    volatile float _bpm = 100, _gain = 0.5f;
    volatile int _beats = 4, _shown = -1;
    volatile Groove? _groove;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
    public float Bpm { get => _bpm; set => _bpm = Math.Clamp(value, 30, 260); }
    public int BeatsPerBar { get => _beats; set => _beats = Math.Clamp(value, 1, 12); }
    /// <summary>null: düz metronom. Değişiklik ölçü başında duyulur.</summary>
    public Groove? Groove { get => _groove; set => _groove = value; }
    public float Gain { get => _gain; set => _gain = value; }
    /// <summary>Ölçüdeki şu anki vuruş (0 = vurgulu); başlamadıysa -1.</summary>
    public int CurrentBeat => _shown;
    public float TakePeak() { float p = _peak; _peak = 0; return p; }
    public double BarFrames(int rate) => (_groove != null ? Groove.Beats : _beats) * 60.0 / _bpm * rate;

    /// <summary>Sıradaki örneği üretir. barStart: bu örnek ölçünün ilk vuruşu.</summary>
    public float Next(int rate, out bool barStart)
    {
        barStart = false;
        if (_bankRate != rate) Prepare(rate);
        if (_phase >= 1)
        {
            _phase -= 1;
            int spb = _cur?.StepsPerBeat ?? 1, total = _cur != null ? spb * Groove.Beats : _beats;
            if (++_step >= total || !_started)
            {
                _started = true; _step = 0; barStart = true;
                _cur = _groove; spb = _cur?.StepsPerBeat ?? 1;
            }
            if (_step % spb == 0) _shown = _step / spb;
            if (_cur is not { } g) Hit(_step == 0 ? Accent : Tick, 1);
            else
            {
                Hit(Kick, g.Kick[_step]); Hit(Snare, g.Snare[_step]);
                if (g.Hat[_step] != '.') _at[Open] = int.MaxValue; // kapalı zil açığı susturur
                Hit(Hat, g.Hat[_step]); Hit(Open, g.Open[_step]);
            }
        }
        _phase += _bpm / 60.0 / rate * (_cur?.StepsPerBeat ?? 1);

        float v = 0;
        for (int k = 0; k < Voices; k++)
        {
            var b = _bank[k];
            if (_at[k] < b.Length) v += b[_at[k]++] * _vel[k];
        }
        // Davullar üst üste gelince patlamasın.
        if (_cur != null) v = MathF.Tanh(v * 0.8f);
        v *= _gain;
        float m = Math.Abs(v);
        if (m > _peak) _peak = m;
        return v;
    }

    void Hit(int voice, char c) { if (c != '.') Hit(voice, c == 'x' ? 1f : 0.35f); }
    void Hit(int voice, float vel) { _at[voice] = 0; _vel[voice] = vel; }

    /// <summary>Davul seslerini hesaplar; hazır ses dosyası kullanılmaz.</summary>
    public void Prepare(int rate)
    {
        var rnd = new Random(7);
        float[] Make(double seconds, Func<double, double> f)
        {
            var b = new float[(int)(seconds * rate)];
            for (int i = 0; i < b.Length; i++)
            {
                double t = (double)i / rate, edge = Math.Min(1, Math.Min(i / 24.0, (b.Length - 1 - i) / 64.0));
                b[i] = (float)(f(t) * edge);
            }
            return b;
        }
        double last = 0, prev = 0;
        double High() { double n = rnd.NextDouble() * 2 - 1; double h = 0.6 * (last + n - prev); prev = n; last = h; return h; }
        double Sin(double hz, double t) => Math.Sin(2 * Math.PI * hz * t);
        _bank =
        [
            Make(0.045, t => Sin(1760, t) * Math.Exp(-t * 110) * 0.9),
            Make(0.045, t => Sin(1175, t) * Math.Exp(-t * 110) * 0.6),
            // Kick: hızla pesleşen sinüs + kısa vuruş sesi
            Make(0.28, t => (Math.Sin(2 * Math.PI * (48 * t + 5.2 * (1 - Math.Exp(-t * 32)))) * Math.Exp(-t * 13) + High() * Math.Exp(-t * 400) * 0.4) * 0.95),
            Make(0.2, t => (Sin(186, t) * Math.Exp(-t * 28) * 0.5 + High() * Math.Exp(-t * 22) * 0.85) * 0.8),
            Make(0.06, t => High() * Math.Exp(-t * 85) * 0.42),
            Make(0.35, t => High() * Math.Exp(-t * 11) * 0.38),
        ];
        _bankRate = rate;
    }

    public int Read(Span<byte> buffer)
    {
        var f = MemoryMarshal.Cast<byte, float>(buffer);
        for (int i = 0; i + 1 < f.Length; i += 2) f[i] = f[i + 1] = Next(Rate, out _);
        return buffer.Length;
    }
}
