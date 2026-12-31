using System.Runtime.InteropServices;
using NAudio.Wave;

namespace RiffRelay.Audio;

/// <summary>
/// Belleğe açılmış şarkı. Tonu bozmadan yavaşlatır (WSOLA), A-B arasını tekrarlar.
/// </summary>
public sealed class PracticeTrack : IWaveProvider
{
    const int H = 1024, N = H * 2, Search = 512, Sub = 4;
    static readonly float[] Win = [.. Enumerable.Range(0, N).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N)))];

    readonly short[] _pcm;
    readonly object _lock = new();
    readonly float[] _tail = new float[H * 2], _block = new float[H * 2];
    int _blockPos = H, _prev;
    double _pos;
    bool _jump = true, _playing, _loop;
    double _a = -1, _b = -1;
    float _peak;
    public float TakePeak() { float p = _peak; _peak = 0; return p; }
    float _env, _gain = 1, _g = 1;
    double _speed = 1;

    public int Frames { get; }
    public int Rate { get; }
    public WaveFormat WaveFormat { get; }
    public double Length => (double)Frames / Rate;

    public PracticeTrack(short[] stereo, int rate)
    {
        _pcm = stereo; Rate = rate; Frames = stereo.Length / 2;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
    }

    /// <summary>MP3, WAV, M4A, FLAC, WMA… Windows'un açabildiği her şey.</summary>
    public static PracticeTrack Load(string path)
    {
        using var r = new MediaFoundationReader(path);
        var f = r.WaveFormat;
        if (f.BitsPerSample is not (16 or 24)) throw new NotSupportedException(L.T("Bu ses biçimi desteklenmiyor."));
        if (r.TotalTime.TotalMinutes > 20) throw new NotSupportedException(L.T("Şarkı 20 dakikadan uzun olamaz."));
        var ms = new System.IO.MemoryStream((int)Math.Max(r.Length, 4096));
        var buf = new byte[f.AverageBytesPerSecond];
        for (int n; (n = r.Read(buf.AsSpan())) > 0;) ms.Write(buf, 0, n);
        if (f.BitsPerSample == 24)
        {
            // 24 bit: her örneğin üst iki baytı.
            var b = ms.GetBuffer(); int k = 0;
            for (int i = 0; i + 2 < ms.Length; i += 3) { b[k++] = b[i + 1]; b[k++] = b[i + 2]; }
            ms.SetLength(k);
        }
        var src = MemoryMarshal.Cast<byte, short>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
        int ch = f.Channels, frames = src.Length / ch;
        if (frames < N) throw new NotSupportedException(L.T("Dosyada çalınacak ses yok."));
        var pcm = new short[frames * 2];
        for (int i = 0; i < frames; i++) { pcm[i * 2] = src[i * ch]; pcm[i * 2 + 1] = src[i * ch + (ch > 1 ? 1 : 0)]; }
        return new(pcm, f.SampleRate);
    }

    public bool Playing { get { lock (_lock) return _playing; } set { lock (_lock) _playing = value; } }
    public bool Loop { get { lock (_lock) return _loop; } set { lock (_lock) _loop = value; } }
    public float Gain { set { lock (_lock) _gain = value; } }
    public double Speed { get { lock (_lock) return _speed; } set { lock (_lock) _speed = Math.Clamp(value, 0.4, 1.2); } }
    public double Position
    {
        get { lock (_lock) return Math.Min(_pos, Frames) / Rate; }
        set { lock (_lock) { _pos = Math.Clamp(value * Rate, 0, Frames - 1); _jump = true; } }
    }
    /// <summary>Tekrar bölgesi (saniye). null: yok.</summary>
    public (double A, double B)? Region
    {
        get { lock (_lock) return _b > _a && _a >= 0 ? (_a / Rate, _b / Rate) : null; }
        set
        {
            lock (_lock)
            {
                if (value is { } v && v.B - v.A >= 0.3) (_a, _b) = (Math.Max(0, v.A * Rate), Math.Min(Frames, v.B * Rate));
                else (_a, _b) = (-1, -1);
            }
        }
    }

    public int Read(Span<byte> buffer)
    {
        var o = MemoryMarshal.Cast<byte, float>(buffer);
        lock (_lock)
        {
            for (int i = 0; i + 1 < o.Length; i += 2)
            {
                // Başlat/duraklat tıkırtısız olsun.
                _env = Math.Clamp(_env + (_playing ? 0.002f : -0.002f), 0, 1);
                if (_env <= 0) { o[i..].Clear(); break; }
                if (_blockPos >= H) NextBlock();
                if (_env <= 0) { o[i..].Clear(); break; }
                _g += (_gain - _g) * 0.002f;
                float g = _env * _g;
                float pk = Math.Abs(_block[_blockPos * 2] * g);
                if (pk > _peak) _peak = pk;
                o[i] = _block[_blockPos * 2] * g;
                o[i + 1] = _block[_blockPos * 2 + 1] * g;
                _blockPos++;
            }
        }
        return buffer.Length;
    }

    void NextBlock()
    {
        bool region = _b > _a && _a >= 0;
        double end = region ? _b : Frames;
        if (_pos >= end)
        {
            if (region && _pos < _b + H * 2 || !region && _loop) { _pos = region ? _a : 0; _jump = true; Repeated(); }
            else if (_pos >= Frames)
            {
                // Şarkı bitti: başa sar ve sessizce dur.
                _pos = 0; _jump = true; _playing = false; _env = 0;
                Array.Clear(_tail); Array.Clear(_block); _blockPos = H;
                return;
            }
        }

        int natural = _prev + H, target = (int)_pos, s;
        if (_jump) s = target;
        else if (_speed == 1) { s = natural; _pos = s; }
        else s = BestMatch(natural, target);
        _jump = false;

        for (int i = 0; i < H; i++)
        {
            float w = Win[i], w2 = Win[H + i];
            _block[i * 2] = _tail[i * 2] + w * X(s + i, 0);
            _block[i * 2 + 1] = _tail[i * 2 + 1] + w * X(s + i, 1);
            _tail[i * 2] = w2 * X(s + H + i, 0);
            _tail[i * 2 + 1] = w2 * X(s + H + i, 1);
        }
        _prev = s; _pos += H * _speed; _blockPos = 0;
    }

    // Hız çalışması: her iki tekrarda %5 hızlan, normal hıza gelince dur.
    int _reps;
    bool _trainer;
    public bool Trainer { get { lock (_lock) return _trainer; } set { lock (_lock) { _trainer = value; _reps = 0; } } }
    void Repeated() { if (_trainer && _speed < 1 && ++_reps % 2 == 0) _speed = Math.Min(1, Math.Round(_speed + 0.05, 2)); }

    float X(int frame, int ch) => (uint)frame < (uint)Frames ? _pcm[frame * 2 + ch] / 32768f : 0;

    // Önceki parçanın doğal devamına en çok benzeyen yeri bulur; dalgalar üst üste binince ses bozulmaz.
    int BestMatch(int natural, int target)
    {
        int best = target; double bestC = double.MinValue;
        for (int d = -Search; d <= Search; d += Sub) Try(target + d, Sub);
        int c0 = best; bestC = double.MinValue;
        for (int d = -Sub; d <= Sub; d++) Try(c0 + d, 2);
        return best;

        void Try(int p, int step)
        {
            double xy = 0, yy = 1e-6;
            for (int i = 0; i < H; i += step)
            {
                float x = X(natural + i, 0) + X(natural + i, 1), y = X(p + i, 0) + X(p + i, 1);
                xy += x * y; yy += y * y;
            }
            double c = xy / Math.Sqrt(yy);
            if (c > bestC) { bestC = c; best = p; }
        }
    }

    /// <summary>Şarkının genel görüntüsü için tepe değerleri.</summary>
    public float[] Overview(int points)
    {
        var o = new float[points];
        for (int k = 0; k < points; k++)
        {
            int a = (int)((long)Frames * k / points), b = (int)((long)Frames * (k + 1) / points), m = 0;
            for (int i = a; i < b; i += 4) m = Math.Max(m, Math.Abs((int)_pcm[i * 2]));
            o[k] = m / 32768f;
        }
        return o;
    }
}
