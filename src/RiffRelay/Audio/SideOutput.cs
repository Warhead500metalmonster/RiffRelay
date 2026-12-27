using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RiffRelay.Audio;

/// <summary>Metronom ve kayıt dinleme için gitardan bağımsız ikinci akış. Aynı process'te çalar, Discord da duyar.</summary>
public sealed class SideOutput : IDisposable
{
    readonly MMDeviceEnumerator _en = new();
    readonly MMDevice _dev;
    readonly WasapiPlayer _out;
    volatile bool _disposed;

    /// <summary>Kaynak bittiğinde (null) ya da aygıt kaybolduğunda (hata) başka bir iş parçacığından çağrılır.</summary>
    public event Action<Exception?>? Ended;

    public SideOutput(string deviceId, IWaveProvider source)
    {
        _dev = _en.GetDevice(deviceId);
        _out = new WasapiPlayerBuilder().WithDevice(_dev).WithSharedMode().Build();
        _out.PlaybackStopped += (_, e) => { if (!_disposed) Ended?.Invoke(e.Exception); };
        _out.Init(source);
        _out.Play();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _out.Dispose(); } catch { }
        _dev.Dispose(); _en.Dispose();
    }
}

public sealed class Metronome : IWaveProvider
{
    const int Rate = 48000, ClickLen = Rate * 45 / 1000;
    double _phase = 1; // ilk karede hemen vur
    float _peak;
    public float TakePeak() { float p = _peak; _peak = 0; return p; }
    int _beat = -1, _pos = ClickLen;
    volatile float _bpm = 100, _gain = 0.5f;
    volatile int _beats = 4, _shown = -1;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
    public float Bpm { get => _bpm; set => _bpm = Math.Clamp(value, 30, 260); }
    public int BeatsPerBar { get => _beats; set => _beats = Math.Clamp(value, 1, 12); }
    public float Gain { get => _gain; set => _gain = value; }
    /// <summary>Ölçüdeki şu anki vuruş (0 = vurgulu); başlamadıysa -1.</summary>
    public int CurrentBeat => _shown;

    public int Read(Span<byte> buffer)
    {
        var f = MemoryMarshal.Cast<byte, float>(buffer);
        double step = _bpm / 60.0 / Rate;
        float g = _gain;
        for (int i = 0; i + 1 < f.Length; i += 2)
        {
            if (_phase >= 1)
            {
                _phase -= 1;
                _beat = (_beat + 1) % _beats;
                _pos = 0; _shown = _beat;
            }
            float v = 0;
            if (_pos < ClickLen)
            {
                double t = (double)_pos / Rate, hz = _beat == 0 ? 1760 : 1175;
                double env = Math.Min(1, _pos / 24.0) * Math.Exp(-t * 110);
                v = (float)(Math.Sin(2 * Math.PI * hz * t) * env * (_beat == 0 ? 0.9 : 0.6)) * g;
                _pos++;
            }
            f[i] = f[i + 1] = v;
            if (v > _peak) _peak = v;
            _phase += step;
        }
        return buffer.Length;
    }
}

/// <summary>16 bit WAV kaydını çalar; konum değiştirme ve ses seviyesi destekler.</summary>
public sealed class TakeSource : IWaveProvider, IDisposable
{
    readonly WaveFileReader _r;
    readonly object _lock = new();
    bool _closed;
    public volatile float Gain = 1;

    public TakeSource(string path)
    {
        _r = new WaveFileReader(path);
        if (_r.WaveFormat.BitsPerSample != 16) { _r.Dispose(); throw new NotSupportedException("Bu WAV biçimi burada çalınamıyor."); }
    }

    public WaveFormat WaveFormat => _r.WaveFormat;
    public double Length => (double)_r.Length / _r.WaveFormat.AverageBytesPerSecond;
    public double Position
    {
        get { lock (_lock) return _closed ? 0 : (double)_r.Position / _r.WaveFormat.AverageBytesPerSecond; }
        set { lock (_lock) if (!_closed) { long p = (long)(value * _r.WaveFormat.AverageBytesPerSecond); _r.Position = Math.Clamp(p - p % _r.WaveFormat.BlockAlign, 0, _r.Length); } }
    }

    public int Read(Span<byte> buffer)
    {
        lock (_lock)
        {
            if (_closed) return 0;
            int n = _r.Read(buffer);
            float g = Gain;
            foreach (ref short s in MemoryMarshal.Cast<byte, short>(buffer[..n])) s = (short)Math.Clamp(s * g, -32768, 32767);
            return n;
        }
    }

    public void Dispose() { lock (_lock) { _closed = true; _r.Dispose(); } }
}
