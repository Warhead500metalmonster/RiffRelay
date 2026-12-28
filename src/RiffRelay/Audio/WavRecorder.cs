using NAudio.Wave;

namespace RiffRelay.Audio;

/// <summary>Sesi ayrı bir iş parçacığında diske yazar; disk yavaşlasa da canlı ses beklemez.</summary>
public sealed class WavRecorder : IDisposable
{
    const int Frames = 1 << 18, Mask = Frames - 1; // ~5 sn
    readonly float[] _ring;
    // Bellek önceden ayrılır: kayıt başlarken büyük ayırma canlı sesi duraklatmasın.
    static float[]? _spare = Warm();
    static float[] Warm() { var a = GC.AllocateUninitializedArray<float>(Frames * 2, pinned: true); Array.Fill(a, 0f); return a; }
    /// <summary>Uygulama açılırken çağrılır.</summary>
    public static void Prepare() => _ = _spare;
    readonly WaveFileWriter _writer;
    readonly Thread _thread;
    readonly int _rate;
    long _w, _r;
    volatile bool _stop;

    public string Path { get; }
    public volatile string? Error;
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Volatile.Read(ref _r) / _rate);

    public WavRecorder(string path, int rate)
    {
        Path = path; _rate = rate;
        _ring = Interlocked.Exchange(ref _spare, null) ?? Warm();
        _writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 2));
        _thread = new Thread(Run) { IsBackground = true, Name = "Kayıt" };
        _thread.Start();
    }

    public void Push(ReadOnlySpan<float> stereo)
    {
        int n = stereo.Length / 2;
        if (_stop || Error != null) return;
        if (_w - Volatile.Read(ref _r) + n > Frames) { Error = L.T("Disk kayda yetişemedi."); return; }
        for (int i = 0; i < n; i++)
        {
            int p = (int)((_w + i) & Mask) * 2;
            _ring[p] = stereo[i * 2]; _ring[p + 1] = stereo[i * 2 + 1];
        }
        Volatile.Write(ref _w, _w + n);
    }

    void Run()
    {
        var buf = new short[8192];
        int sinceFlush = 0;
        try
        {
            while (true)
            {
                bool last = _stop;
                long avail = Volatile.Read(ref _w) - _r;
                while (avail > 0)
                {
                    int n = (int)Math.Min(avail, buf.Length / 2);
                    for (int i = 0; i < n; i++)
                    {
                        int p = (int)((_r + i) & Mask) * 2;
                        buf[i * 2] = ToShort(_ring[p]); buf[i * 2 + 1] = ToShort(_ring[p + 1]);
                    }
                    _writer.WriteSamples(buf, 0, n * 2);
                    Volatile.Write(ref _r, _r + n);
                    avail -= n; sinceFlush += n;
                }
                // Başlığı düzenli güncelle: bilgisayar kapansa bile dosya açılabilsin.
                if (sinceFlush > _rate) { _writer.Flush(); sinceFlush = 0; }
                if (last) break;
                Thread.Sleep(30);
            }
        }
        catch (Exception e) { Error = L.T("Kayıt yazılamadı: ") + e.Message; }
        try { _writer.Dispose(); } catch (Exception e) { Error ??= L.T("Kayıt kapatılamadı: ") + e.Message; }
    }

    static short ToShort(float v) => (short)Math.Clamp(MathF.Round(v * 32768f), -32768f, 32767f);

    public void Dispose() { _stop = true; if (_thread.Join(5000)) Interlocked.CompareExchange(ref _spare, _ring, null); }
}
