namespace RiffRelay.Audio;

public enum LoopState { Empty, Recording, Playing, Overdub, Stopped }

/// <summary>
/// Gitarın üstüne katman kaydeden döngü. Giriş sesiyle aynı saatte çalıştığı için kaymaz;
/// üstüne kayıtta, duyulan ile çalınan arasındaki gecikme kadar geriye yazar, böylece katmanlar üst üste oturur.
/// </summary>
public sealed class Looper
{
    public const int MaxSeconds = 120;
    const int Fade = 220; // ~5 ms: başlangıç ve bitiş tıkırdamasın

    readonly object _lock = new();
    float[] _base = [], _layer = [];
    int _rate = 44100, _len, _pos, _fadeIn;
    LoopState _state;
    float _guitar = 1, _loop = 1, _g = 1, _l, _peakG, _peakL;
    bool _canUndo;
    int _layers;

    public LoopState State { get { lock (_lock) return _state; } }
    public int Layers { get { lock (_lock) return _layers; } }
    public bool CanUndo { get { lock (_lock) return _canUndo; } }
    public float GuitarGain { set { lock (_lock) _guitar = value; } }
    public float LoopGain { set { lock (_lock) _loop = value; } }
    public (double Position, double Length) Time
    {
        get { lock (_lock) return ((double)_pos / _rate, (double)(_state == LoopState.Recording ? _pos : _len) / _rate); }
    }
    public (float Guitar, float Loop) TakePeaks() { lock (_lock) { var r = (_peakG, _peakL); _peakG = _peakL = 0; return r; } }

    /// <summary>Ses başlarken çağrılır. Hız değiştiyse eski döngü yanlış tonda çalacağı için silinir.</summary>
    public void Attach(int rate)
    {
        lock (_lock)
        {
            if (_state == LoopState.Recording || rate != _rate) Reset();
            else if (_state == LoopState.Overdub) _state = LoopState.Playing;
            _rate = rate;
        }
    }

    float[]? _spare;
    /// <summary>İlk kaydın belleğini ses başlamadan hazırlar; çalarken büyük ayırma sesi duraklatmasın.</summary>
    public void Prepare(int rate) { if (State == LoopState.Empty && _spare?.Length != rate * MaxSeconds * 2) _spare = new float[rate * MaxSeconds * 2]; }

    void Reset() { _state = LoopState.Empty; _base = []; _layer = []; _len = _pos = _layers = 0; _canUndo = false; }
    public void Clear() { lock (_lock) Reset(); }

    /// <summary>Ana düğme: kaydet → döndür → üstüne kaydet → döndür…</summary>
    public void Press()
    {
        LoopState st; int len, rate; float[] b, l;
        lock (_lock) { st = _state; len = _len; rate = _rate; b = _base; l = _layer; }
        switch (st)
        {
            case LoopState.Empty:
                // Bellek ses iş parçacığının dışında ayrılır.
                var buf = Interlocked.Exchange(ref _spare, null) is { } sp && sp.Length == rate * MaxSeconds * 2 ? sp : new float[rate * MaxSeconds * 2];
                lock (_lock) { _base = buf; _layer = []; _pos = 0; _fadeIn = 0; _state = LoopState.Recording; }
                break;
            case LoopState.Recording: lock (_lock) CloseLoop(); break;
            case LoopState.Overdub: lock (_lock) _state = LoopState.Playing; break;
            default:
                var merged = new float[len * 2]; var fresh = new float[len * 2];
                for (int i = 0; i < merged.Length; i++) merged[i] = b[i] + (l.Length > i ? l[i] : 0);
                lock (_lock)
                {
                    if (!ReferenceEquals(_base, b)) return;
                    _base = merged; _layer = fresh; _canUndo = true; _layers++;
                    if (_state == LoopState.Stopped) _pos = 0;
                    _fadeIn = 0; _state = LoopState.Overdub;
                }
                break;
        }
    }

    void CloseLoop()
    {
        if (_pos < _rate / 4) { Reset(); return; } // yanlışlıkla basıldı
        _len = _pos; _pos = 0; _layers = 1; _state = LoopState.Playing;
        // Döngü noktasında dalga sıçramasın.
        int f = Math.Min(Fade, _len / 4);
        for (int i = 0; i < f; i++)
        {
            float w = (float)i / f; int e = _len - 1 - i;
            _base[i * 2] *= w; _base[i * 2 + 1] *= w; _base[e * 2] *= w; _base[e * 2 + 1] *= w;
        }
    }

    public void PlayStop()
    {
        lock (_lock)
        {
            if (_state == LoopState.Recording) CloseLoop();
            if (_state is LoopState.Playing or LoopState.Overdub) _state = LoopState.Stopped;
            else if (_state == LoopState.Stopped) { _pos = 0; _state = LoopState.Playing; }
        }
    }

    public void Undo()
    {
        lock (_lock)
        {
            if (!_canUndo) return;
            _layer = []; _canUndo = false; _layers--;
            if (_state == LoopState.Overdub) _state = LoopState.Playing;
        }
    }

    /// <summary>Giriş bloğunu yerinde işler: gitar sesini ayarlar, döngüyü ekler.</summary>
    public void Process(Span<float> s, int latencyFrames)
    {
        lock (_lock)
        {
            for (int i = 0; i + 1 < s.Length; i += 2)
            {
                _g += (_guitar - _g) * 0.002f;
                float inL = s[i] * _g, inR = s[i + 1] * _g, outL = 0, outR = 0;
                bool playing = _state is LoopState.Playing or LoopState.Overdub;
                _l += ((playing ? _loop : 0) - _l) * 0.004f;
                if (_state == LoopState.Recording)
                {
                    float w = _fadeIn < Fade ? (float)_fadeIn++ / Fade : 1;
                    _base[_pos * 2] = inL * w; _base[_pos * 2 + 1] = inR * w;
                    if (++_pos * 2 >= _base.Length) CloseLoop();
                }
                else if (playing)
                {
                    int p = _pos * 2;
                    outL = _base[p]; outR = _base[p + 1];
                    if (_layer.Length > 0) { outL += _layer[p]; outR += _layer[p + 1]; }
                    if (_state == LoopState.Overdub)
                    {
                        float w = _fadeIn < Fade ? (float)_fadeIn++ / Fade : 1;
                        int q = _pos - latencyFrames % _len;
                        if (q < 0) q += _len;
                        _layer[q * 2] += inL * w; _layer[q * 2 + 1] += inR * w;
                    }
                    if (++_pos >= _len) _pos = 0;
                    outL *= _l; outR *= _l;
                }
                _peakG = Math.Max(_peakG, Math.Max(Math.Abs(inL), Math.Abs(inR)));
                _peakL = Math.Max(_peakL, Math.Max(Math.Abs(outL), Math.Abs(outR)));
                s[i] = inL + outL; s[i + 1] = inR + outR;
            }
        }
    }

    /// <summary>Döngüyü (bütün katmanlarıyla) kaydetmek için kopyalar.</summary>
    public (float[] Stereo, int Rate)? Export()
    {
        float[] b, l; int len, rate;
        lock (_lock) { if (_len == 0) return null; (b, l, len, rate) = (_base, _layer, _len, _rate); }
        var o = new float[len * 2];
        for (int i = 0; i < o.Length; i++) o[i] = b[i] + (l.Length > 0 ? l[i] : 0);
        return (o, rate);
    }
}
