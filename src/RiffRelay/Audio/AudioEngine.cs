using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RiffRelay.Audio;

public enum LatencyMode { Dusuk, Normal, Guvenli }

public sealed record EngineOptions(string InputId, string OutputId, LatencyMode Mode)
{
    /// <summary>Yalnızca test için: giriş olarak bir hoparlörün çaldığı sesi kullan.</summary>
    public bool InputIsLoopback { get; init; }
    /// <summary>Gerçek giriş yerine yapay gitar akoru (tanıtım ve test).</summary>
    public bool Demo { get; init; }
}

/// <summary>WASAPI paylaşımlı mod, olay güdümlü canlı köprü. Ses bu process'in içinde çalınır.</summary>
public sealed class AudioEngine : IDisposable
{
    readonly EngineOptions _opt;
    readonly ManualResetEvent _stop = new(false);
    readonly ManualResetEventSlim _capOpen = new(), _renOpen = new(), _bridgeReady = new();
    Thread? _capThread, _renThread;
    ClockBridge? _bridge;
    volatile Exception? _error;
    volatile WavRecorder? _rec;
    volatile bool _stopping;
    float _inL, _inR, _out;
    int _lateWakes, _queueFrames;
    double _inDelayMs, _outDelayMs = -1; // Windows zaman damgalarından ölçülür

    public AudioEngine(EngineOptions opt) => _opt = opt;

    public int InRate { get; private set; }
    public int OutRate { get; private set; }
    public int InPeriod { get; private set; }
    public int OutPeriod { get; private set; }
    public bool InLowLatency { get; private set; }
    public bool OutLowLatency { get; private set; }
    public ClockBridge? Bridge => _bridge;
    /// <summary>Akort aletinin dinlediği giriş sesi.</summary>
    public MonoTap Tap { get; } = new();
    /// <summary>Gitar ve döngü sesini ayarlar; ses yeniden başlasa da döngü kaybolmasın diye dışarıdan verilir.</summary>
    public Looper Loop { get; init; } = new();
    MixCapture? _mix;
    int LatencyFrames => (int)(EstimatedLatencyMs * InRate / 1000);
    public Exception? Fault => _stopping ? null : _error;
    public int LateWakes => Volatile.Read(ref _lateWakes);
    public int Dropouts => (_bridge?.Underruns ?? 0) + (_bridge?.Resyncs ?? 0) + Volatile.Read(ref _lateWakes);
    public WavRecorder? Recorder => _rec;

    /// <summary>
    /// Girişten çıkışa tahmini gecikme: aygıttan bize geliş + tampon + bizden çalınmaya kadar.
    /// Aygıtların Windows'a bildirmediği iç (analog/USB) gecikmesi dahil değildir.
    /// </summary>
    public double EstimatedLatencyMs => _bridge == null || OutRate == 0 ? 0 :
        InputDelayMs + (_bridge.Primed ? _bridge.BufferedMs : _bridge.TargetMs) + OutputDelayMs;
    public double InputDelayMs => Volatile.Read(ref _inDelayMs);
    public double OutputDelayMs => Volatile.Read(ref _outDelayMs) is >= 0 and var d ? d : (_queueFrames + OutPeriod) * 1000.0 / OutRate;

    static double Smooth(double old, double v) => old + (v - old) * 0.05;

    public void Start()
    {
        _capThread = new Thread(() => Guard(Capture, _capOpen)) { IsBackground = true, Name = "Giriş", Priority = ThreadPriority.Highest };
        _renThread = new Thread(() => Guard(Render, _renOpen)) { IsBackground = true, Name = "Çıkış", Priority = ThreadPriority.Highest };
        _capThread.Start(); _renThread.Start();
        bool ok = _capOpen.Wait(8000) & _renOpen.Wait(8000);
        if (_error == null && ok)
        {
            double margin = _opt.Mode switch { LatencyMode.Dusuk => 0.003, LatencyMode.Normal => 0.007, _ => 0.018 };
            _bridge = new ClockBridge(InRate, OutRate, InPeriod, OutPeriod, margin);
            Loop.Attach(InRate);
            Loop.Prepare(InRate);
            _bridgeReady.Set();
            return;
        }
        var e = _error ?? new TimeoutException("Ses aygıtı yanıt vermedi.");
        Dispose();
        throw e;
    }

    void Guard(Action body, ManualResetEventSlim opened)
    {
        int idx = 0;
        IntPtr h = AvSetMmThreadCharacteristics("Pro Audio", ref idx);
        try { body(); }
        catch (Exception e) { _error ??= e; _stop.Set(); }
        finally { opened.Set(); if (h != IntPtr.Zero) AvRevertMmThreadCharacteristics(h); }
    }

    bool WaitForBridge()
    {
        while (!_bridgeReady.Wait(50)) if (_stop.WaitOne(0)) return false;
        return true;
    }

    unsafe void Capture()
    {
        using var en = new MMDeviceEnumerator();
        using var dev = en.GetDevice(_opt.InputId);
        using var ev = new AutoResetEvent(false);
        using var client = Open(dev, ev, _opt.InputIsLoopback, true, out var fmt, out int period, out bool low);
        InRate = fmt.SampleRate; InPeriod = period; InLowLatency = low;
        _capOpen.Set();
        if (!WaitForBridge()) return;

        var bridge = _bridge!;
        var cap = client.AudioCaptureClient;
        int ch = fmt.Channels;
        var tmp = new float[Math.Max(client.BufferSize, 8192) * 2];
        var waits = new WaitHandle[] { ev, _stop };
        long lastData = Stopwatch.GetTimestamp();
        client.Start();
        try
        {
            while (true)
            {
                int w = WaitHandle.WaitAny(waits, 500);
                if (w == 1) return;
                long now = Stopwatch.GetTimestamp();
                bool any = false;
                int latency = LatencyFrames;
                while (cap.GetNextPacketSize() > 0)
                {
                    IntPtr ptr = cap.GetBuffer(out int frames, out var flags, out _, out long qpc);
                    if (frames == 0) { cap.ReleaseBuffer(0); break; }
                    int n = Math.Min(frames, tmp.Length / 2);
                    var span = tmp.AsSpan(0, n * 2);
                    if ((flags & AudioClientBufferFlags.Silent) != 0) span.Clear();
                    else
                    {
                        float* src = (float*)ptr;
                        float pl = 0, pr = 0;
                        for (int i = 0; i < n; i++)
                        {
                            float l = src[i * ch], r = ch > 1 ? src[i * ch + 1] : l;
                            span[i * 2] = l; span[i * 2 + 1] = r;
                            pl = Math.Max(pl, Math.Abs(l)); pr = Math.Max(pr, Math.Abs(r));
                        }
                        if (pl > _inL) _inL = pl;
                        if (pr > _inR) _inR = pr;
                    }
                    if (_opt.Demo) DemoGuitar(span);
                    cap.ReleaseBuffer(frames);
                    if ((flags & AudioClientBufferFlags.TimestampError) == 0 && qpc > 0)
                    {
                        double age = now * 1000.0 / Stopwatch.Frequency - qpc / 1e4 - frames * 1000.0 / InRate;
                        if (age is >= 0 and < 200) Volatile.Write(ref _inDelayMs, Smooth(_inDelayMs, age));
                    }
                    if (_mix == null) _rec?.Push(span);
                    Tap.Push(span);
                    Loop.Process(span, latency);
                    bridge.Push(span, now);
                    any = true;
                }
                if (any) lastData = now;
                else if (!_opt.InputIsLoopback && Stopwatch.GetElapsedTime(lastData).TotalSeconds > 3)
                    throw new TimeoutException("Girişten ses gelmiyor.");
            }
        }
        finally { try { client.Stop(); } catch { } }
    }

    static readonly int[] DemoNotes = [0, 3, 5, 7];
    long _demoFrame;
    void DemoGuitar(Span<float> s)
    {
        for (int i = 0; i + 1 < s.Length; i += 2)
        {
            double t = _demoFrame++ / (double)InRate, u = t % 1.4;
            double hz = 110 * Math.Pow(2, DemoNotes[(int)(t / 1.4) % 4] / 12.0);
            double v = 0;
            for (int h = 1; h < 8; h++) v += 0.3 / h * Math.Exp(-u * (1.3 + 0.6 * h)) * Math.Sin(2 * Math.PI * hz * h * t);
            s[i] = (float)v; s[i + 1] = (float)(v * 0.85);
            if (Math.Abs(s[i]) > _inL) { _inL = Math.Abs(s[i]); _inR = _inL * 0.85f; }
        }
    }

    unsafe void Render()
    {
        using var en = new MMDeviceEnumerator();
        using var dev = en.GetDevice(_opt.OutputId);
        using var ev = new AutoResetEvent(false);
        using var client = Open(dev, ev, false, false, out var fmt, out int period, out bool low);
        OutRate = fmt.SampleRate; OutPeriod = period; OutLowLatency = low;
        // Discord görüşmesi açıkken Windows'un gitarı kısmasını engelle.
        try { dev.AudioSessionManager.AudioSessionControl.SetDuckingPreference(true); } catch { }
        int size = client.BufferSize;
        double periodMs = period * 1000.0 / fmt.SampleRate;
        int blocks = _opt.Mode == LatencyMode.Dusuk && periodMs >= 5 ? 1 : 2;
        int queue = Math.Min(size, blocks * period);
        _queueFrames = queue;
        _renOpen.Set();
        if (!WaitForBridge()) return;

        var bridge = _bridge!;
        var ren = client.AudioRenderClient;
        int ch = fmt.Channels;
        var tmp = new float[size * 2];
        var waits = new WaitHandle[] { ev, _stop };

        // Başlangıçta sessizlik koy ki ilk olaya kadar akış boş kalmasın.
        ren.GetBuffer(queue);
        ren.ReleaseBuffer(queue, AudioClientBufferFlags.Silent);
        client.Start();
        long last = Stopwatch.GetTimestamp();
        int warm = 0;
        long sent = queue;
        AudioClockClient? clock = null;
        try { clock = client.AudioClockClient; } catch { }
        try
        {
            while (true)
            {
                int w = WaitHandle.WaitAny(waits, 2000);
                if (w == 1) return;
                if (w == WaitHandle.WaitTimeout) throw new TimeoutException("Çıkış aygıtı yanıt vermiyor.");
                long now = Stopwatch.GetTimestamp();
                int padding = client.CurrentPadding;
                double gapMs = (now - last) * 1000.0 / Stopwatch.Frequency;
                last = now;
                if (warm < 50) warm++;
                else if (padding == 0 && gapMs > periodMs * (blocks + 0.9))
                {
                    Interlocked.Increment(ref _lateWakes);
                    if (blocks < 3) { blocks++; queue = Math.Min(size, blocks * period); _queueFrames = queue; }
                }
                int n = queue - padding;
                if (n <= 0) continue;
                if (clock != null && clock.GetPosition(out ulong pos, out ulong posQpc) && pos > 0)
                {
                    double played = (double)pos / clock.Frequency + now / (double)Stopwatch.Frequency - posQpc / 1e7;
                    double ahead = ((double)sent / OutRate - played) * 1000;
                    if (ahead is >= 0 and < 300) Volatile.Write(ref _outDelayMs, _outDelayMs < 0 ? ahead : Smooth(_outDelayMs, ahead));
                }
                sent += n;
                var span = tmp.AsSpan(0, n * 2);
                bridge.Pull(span, now);
                float peak = 0;
                float* dst = (float*)ren.GetBuffer(n);
                for (int i = 0; i < n; i++)
                {
                    float l = span[i * 2], r = span[i * 2 + 1];
                    peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                    l = Math.Clamp(l, -1f, 1f); r = Math.Clamp(r, -1f, 1f);
                    float* f = dst + i * ch;
                    if (ch == 1) f[0] = (l + r) * 0.5f;
                    else { f[0] = l; f[1] = r; for (int c = 2; c < ch; c++) f[c] = 0; }
                }
                ren.ReleaseBuffer(n, AudioClientBufferFlags.None);
                if (peak > _out) _out = peak;
            }
        }
        finally { try { client.Stop(); } catch { } }
    }

    AudioClient Open(MMDevice dev, AutoResetEvent ev, bool loopback, bool raw,
        out WaveFormat fmt, out int period, out bool low)
    {
        var flags = AudioClientStreamFlags.EventCallback | (loopback ? AudioClientStreamFlags.Loopback : 0);
        for (int attempt = 0; ; attempt++)
        {
            var client = dev.CreateAudioClient();
            try
            {
                // Windows'un "ses iyileştirme" (gürültü engelleme vb.) işlemleri gitarı bozmasın.
                if (raw && !loopback)
                    try { client.SetClientProperties(AudioStreamCategory.Other, AudioClientStreamOptions.Raw); } catch { }
                fmt = client.MixFormat;
                if (fmt.BitsPerSample != 32) throw new NotSupportedException("Aygıtın ses biçimi desteklenmiyor.");
                low = false;
                if (attempt == 0 && !loopback && _opt.Mode != LatencyMode.Guvenli && client.SupportsAudioClient3)
                {
                    var p = client.GetSharedModeEnginePeriod(fmt);
                    uint want = p.MinPeriodInFrames;
                    if (_opt.Mode == LatencyMode.Normal) // en az ~5 ms
                        while (want < fmt.SampleRate / 200 && want + p.FundamentalPeriodInFrames <= p.DefaultPeriodInFrames)
                            want += p.FundamentalPeriodInFrames;
                    client.InitializeSharedAudioStream(flags, want, fmt, Guid.Empty);
                    period = (int)want;
                    low = want < p.DefaultPeriodInFrames;
                }
                else
                {
                    client.Initialize(AudioClientShareMode.Shared, flags, 0, 0, fmt, Guid.Empty);
                    period = (int)Math.Round(client.DefaultDevicePeriod * 1e-7 * fmt.SampleRate);
                }
                client.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle());
                return client;
            }
            catch (Exception e)
            {
                client.Dispose();
                // Aygıt gittiyse tekrar deneme; IAudioClient3 reddedildiyse klasik yola düş.
                if (attempt > 0 || (uint)e.HResult == 0x88890004) throw;
            }
        }
    }

    public (float L, float R, float Out) TakePeaks()
    {
        var r = (_inL, _inR, _out);
        _inL = _inR = _out = 0;
        return r;
    }

    /// <param name="everything">true: uygulamanın çaldığı her şey; false: yalnızca işlenmemiş gitar.</param>
    public void StartRecording(string path, bool everything)
    {
        if (!everything) { _rec = new WavRecorder(path, InRate); return; }
        var rec = new WavRecorder(path, MixCapture.Rate);
        try { _mix = new MixCapture(m => rec.Push(m.Span)); }
        catch { rec.Dispose(); try { System.IO.File.Delete(path); } catch { } throw; }
        _rec = rec;
    }

    public WavRecorder? StopRecording()
    {
        var r = _rec; _rec = null;
        _mix?.Dispose(); _mix = null;
        r?.Dispose();
        return r;
    }

    public void Dispose()
    {
        _stopping = true;
        _stop.Set();
        _capThread?.Join(3000); _renThread?.Join(3000);
        StopRecording();
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW")]
    static extern IntPtr AvSetMmThreadCharacteristics(string task, ref int index);
    [DllImport("avrt.dll")]
    static extern bool AvRevertMmThreadCharacteristics(IntPtr h);
}
