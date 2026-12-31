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

/// <summary>16 ya da 24 bit WAV kaydını çalar; konum değiştirme ve ses seviyesi destekler.</summary>
public sealed class TakeSource : IWaveProvider, IDisposable
{
    readonly WaveFileReader _r;
    readonly object _lock = new();
    bool _closed;
    public volatile float Gain = 1;

    public TakeSource(string path)
    {
        _r = new WaveFileReader(path);
        if (_r.WaveFormat.BitsPerSample is not (16 or 24)) { _r.Dispose(); throw new NotSupportedException(L.T("Bu WAV biçimi burada çalınamıyor.")); }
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
            if (g == 1) return n;
            if (_r.WaveFormat.BitsPerSample == 16)
                foreach (ref short s in MemoryMarshal.Cast<byte, short>(buffer[..n])) s = (short)Math.Clamp(s * g, -32768, 32767);
            else
                for (int i = 0; i + 2 < n; i += 3)
                {
                    int v = Math.Clamp((int)((buffer[i] | buffer[i + 1] << 8 | (sbyte)buffer[i + 2] << 16) * g), -8388608, 8388607);
                    buffer[i] = (byte)v; buffer[i + 1] = (byte)(v >> 8); buffer[i + 2] = (byte)(v >> 16);
                }
            return n;
        }
    }

    public void Dispose() { lock (_lock) { _closed = true; _r.Dispose(); } }
}
