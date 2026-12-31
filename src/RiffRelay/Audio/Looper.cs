namespace RiffRelay.Audio;

/// <summary>Armed: ölçü başını bekliyor, sonra kaydedecek. Waiting: ölçü başını bekliyor, sonra çalacak.</summary>
public enum LoopState { Empty, Armed, Recording, Playing, Overdub, Stopped, Waiting }

/// <summary>
/// Gitarın üstüne katman kaydeden döngü. Giriş sesi ve ritimle aynı saatte çalıştığı için kaymaz.
/// Duyulan ile çalınan arasındaki gecikme kadar geriye yazar, böylece katmanlar üst üste oturur.
/// Ritim çalıyorsa kayıt ölçü başında başlar ve tam ölçüde kapanır.
/// </summary>
public sealed class Looper
{
    public const int MaxSeconds = 120;
    const int Fade = 220; // ~5 ms: başlangıç ve bitiş tıkırdamasın

    readonly object _lock = new();
    float[] _base = [], _layer = [];
    float[]? _spare;
    int _rate = 44100, _len, _pos, _fadeIn, _lat, _tail, _target, _layers;
    LoopState _state;
    Metronome? _rhythm;
    bool _canUndo, _synced, _hold, _thenOverdub, _sync = true;
    float _guitar = 1, _loop = 1, _g = 1, _l, _peakG, _peakL;

    public LoopState State { get { lock (_lock) return _state; } }
    public int Layers { get { lock (_lock) return _layers; } }
    public bool CanUndo { get { lock (_lock) return _canUndo; } }
    public float GuitarGain { set { lock (_lock) _guitar = value; } }
    public float LoopGain { set { lock (_lock) _loop = value; } }
    public bool Sync { set { lock (_lock) _sync = value; } }
    /// <summary>Kapanış istendi, ölçünün bitmesi bekleniyor.</summary>
    public bool Closing { get { lock (_lock) return _state == LoopState.Recording && _target > 0; } }
    /// <summary>Döngü ritimle kaydedildi ama ritmin hızı sonradan değişti.</summary>
    public bool OutOfSync
    {
        get
        {
            lock (_lock)
            {
                if (!_synced || _rhythm == null || _len == 0) return false;
                double bars = _len / _rhythm.BarFrames(_rate);
                return Math.Abs(bars - Math.Round(bars)) > 0.001 * Math.Max(1, bars);
            }
        }
    }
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
            if (_state is LoopState.Recording or LoopState.Armed || rate != _rate) Reset();
            else if (_state == LoopState.Overdub) _state = LoopState.Playing;
            _tail = 0; _rate = rate;
        }
    }

    /// <summary>İlk kaydın belleğini ses başlamadan hazırlar; çalarken büyük ayırma sesi duraklatmasın.</summary>
    public void Prepare(int rate) { if (State == LoopState.Empty && _spare?.Length != rate * MaxSeconds * 2) _spare = new float[rate * MaxSeconds * 2]; }

    /// <summary>Ritmi gitarla aynı saatte çaldırır; null: ritim yok.</summary>
    public void SetRhythm(Metronome? m)
    {
        int rate; lock (_lock) rate = _rate;
        m?.Prepare(rate);
        lock (_lock)
        {
            _rhythm = m;
            if (m == null)
            {
                if (_state == LoopState.Armed) Reset();
                else if (_state == LoopState.Waiting) StartPlaying();
                else if (_state == LoopState.Recording && _target > 0) CloseFree();
            }
            // Dönen döngüye sonradan eklenen ritim döngünün başını bekler.
            _hold = m != null && _synced && _state is LoopState.Playing or LoopState.Overdub;
        }
    }

    void Reset()
    {
        _state = LoopState.Empty; _base = []; _layer = []; _len = _pos = _layers = _tail = _target = 0;
        _canUndo = _synced = _hold = _thenOverdub = false;
    }
    public void Clear() { lock (_lock) Reset(); }

    void StartPlaying() { _pos = 0; _fadeIn = 0; _state = _thenOverdub ? LoopState.Overdub : LoopState.Playing; _thenOverdub = false; }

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
                lock (_lock)
                {
                    _base = buf; _layer = []; _pos = 0; _fadeIn = 0; _target = 0;
                    _synced = _sync && _rhythm != null;
                    _state = _synced ? LoopState.Armed : LoopState.Recording;
                }
                break;
            case LoopState.Armed: lock (_lock) Reset(); break;
            case LoopState.Recording: lock (_lock) { if (_synced) CloseOnBar(); else CloseFree(); } break;
            case LoopState.Overdub: lock (_lock) _state = LoopState.Playing; break;
            case LoopState.Waiting: lock (_lock) { _state = LoopState.Stopped; _thenOverdub = false; } break;
            default:
                var merged = new float[len * 2]; var fresh = new float[len * 2];
                for (int i = 0; i < merged.Length; i++) merged[i] = b[i] + (l.Length > i ? l[i] : 0);
                lock (_lock)
                {
                    if (!ReferenceEquals(_base, b) || _tail > 0) return;
                    _base = merged; _layer = fresh; _canUndo = true; _layers++;
                    _thenOverdub = true;
                    if (_state == LoopState.Stopped && _synced && _rhythm != null) _state = LoopState.Waiting;
                    else { int p = _state == LoopState.Stopped ? 0 : _pos; StartPlaying(); _pos = p; }
                }
                break;
        }
    }

    void CloseFree()
    {
        if (_pos < _rate / 4) { Reset(); return; } // yanlışlıkla basıldı
        _synced = false; _target = 0;
        _len = _pos; _pos = 0; _layers = 1; _state = LoopState.Playing;
        FadeEdge(true); FadeEdge(false);
    }

    // En yakın tam ölçüye yuvarlar: erken basıldıysa ölçünün bitmesini bekler, geç basıldıysa fazlasını atar.
    void CloseOnBar()
    {
        if (_rhythm == null || _target > 0) return;
        double bar = _rhythm.BarFrames(_rate);
        int bars = Math.Max(1, (int)Math.Round(_pos / bar));
        while (bars > 1 && bars * bar * 2 > _base.Length) bars--;
        _target = (int)Math.Round(bars * bar);
        if (_pos >= _target) FinishOnBar();
    }

    void FinishOnBar()
    {
        _len = _target; _target = 0; _layers = 1;
        // Duyulan son vuruşlara çalınan notalar gecikme kadar sonra gelir; onları da sona yaz.
        _tail = Math.Clamp(_len - (_pos - _lat), 0, _len);
        _pos -= _len; _state = LoopState.Playing;
        FadeEdge(true);
        if (_tail == 0) FadeEdge(false);
    }

    void FadeEdge(bool start)
    {
        int f = Math.Min(Fade, _len / 4);
        for (int i = 0; i < f; i++)
        {
            float w = (float)i / f; int k = start ? i : _len - 1 - i;
            _base[k * 2] *= w; _base[k * 2 + 1] *= w;
        }
    }

    public void PlayStop()
    {
        lock (_lock)
        {
            if (_state == LoopState.Recording && !_synced) CloseFree();
            if (_state is LoopState.Playing or LoopState.Overdub) { _state = LoopState.Stopped; _tail = 0; }
            else if (_state == LoopState.Waiting) { _state = LoopState.Stopped; _thenOverdub = false; }
            else if (_state == LoopState.Stopped)
            {
                _thenOverdub = false;
                if (_synced && _rhythm != null) _state = LoopState.Waiting; else StartPlaying();
            }
        }
    }

    public void Undo()
    {
        lock (_lock)
        {
            if (!_canUndo) return;
            _layer = []; _canUndo = false; _layers--;
            if (_state == LoopState.Overdub) _state = LoopState.Playing;
            _thenOverdub = false;
        }
    }

    /// <summary>Giriş bloğunu yerinde işler: gitar sesini ayarlar, döngüyü ve ritmi ekler.</summary>
    public void Process(Span<float> s, int latencyFrames)
    {
        lock (_lock)
        {
            for (int i = 0; i + 1 < s.Length; i += 2)
            {
                float beat = 0;
                if (_rhythm != null)
                {
                    if (_hold && _pos == 0) _hold = false;
                    if (!_hold)
                    {
                        beat = _rhythm.Next(_rate, out bool bar);
                        if (bar && _state == LoopState.Armed) { _state = LoopState.Recording; _pos = 0; _lat = Math.Min(latencyFrames, _rate / 4); }
                        else if (bar && _state == LoopState.Waiting) StartPlaying();
                    }
                }

                _g += (_guitar - _g) * 0.002f;
                // Tam değere otur: %100'de ses hiç değişmesin, sessizde sıfıra yakın sayılar işlemciyi yormasın.
                if (Math.Abs(_guitar - _g) < 1e-4f) _g = _guitar;
                float inL = s[i] * _g, inR = s[i + 1] * _g, outL = 0, outR = 0;
                bool playing = _state is LoopState.Playing or LoopState.Overdub;
                float loop = playing ? _loop : 0;
                _l += (loop - _l) * 0.004f;
                if (Math.Abs(loop - _l) < 1e-4f) _l = loop;
                if (_state == LoopState.Recording)
                {
                    if (_synced)
                    {
                        int q = _pos - _lat;
                        if (q >= 0) { _base[q * 2] = inL; _base[q * 2 + 1] = inR; }
                        _pos++;
                        if (_target > 0 && _pos >= _target) FinishOnBar();
                        else if (_target == 0 && _pos * 2 >= _base.Length) CloseOnBar();
                    }
                    else
                    {
                        _base[_pos * 2] = inL; _base[_pos * 2 + 1] = inR;
                        if (++_pos * 2 >= _base.Length) CloseFree();
                    }
                }
                else if (playing)
                {
                    if (_tail > 0)
                    {
                        int q = _len - _tail;
                        _base[q * 2] = inL; _base[q * 2 + 1] = inR;
                        if (--_tail == 0) FadeEdge(false);
                    }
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
                s[i] = inL + outL + beat; s[i + 1] = inR + outR + beat;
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
