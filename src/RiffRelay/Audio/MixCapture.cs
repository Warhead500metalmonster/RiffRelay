using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RiffRelay.Audio;

/// <summary>
/// Bu uygulamanın çaldığı her şeyi (gitar, döngü, şarkı, metronom) birlikte yakalar.
/// Discord'un pencere sesini alırken kullandığı Windows yöntemiyle aynıdır: arkadaşların ne duyuyorsa o kaydedilir.
/// </summary>
public sealed class MixCapture : IDisposable
{
    public const int Rate = 48000;
    readonly Action<ReadOnlyMemory<float>> _sink;
    readonly ManualResetEvent _stop = new(false);
    readonly ManualResetEventSlim _ready = new();
    readonly Thread _thread;
    Exception? _error;

    public MixCapture(Action<ReadOnlyMemory<float>> sink)
    {
        _sink = sink;
        _thread = new Thread(Run) { IsBackground = true, Name = "Karışım kaydı", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(4000);
        if (_error != null || !_ready.IsSet) { Dispose(); throw _error ?? new TimeoutException(L.T("Karışım kaydı başlatılamadı.")); }
    }

    void Run()
    {
        try
        {
            using var c = AudioClient.ActivateProcessLoopbackAsync((uint)Environment.ProcessId, ProcessLoopbackMode.IncludeTargetProcessTree).GetAwaiter().GetResult();
            using var ev = new AutoResetEvent(false);
            c.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm,
                2_000_000, 0, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2), Guid.Empty);
            c.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle());
            var cap = c.AudioCaptureClient;
            var buf = new float[Rate * 2];
            var waits = new WaitHandle[] { ev, _stop };
            c.Start();
            _ready.Set();
            while (WaitHandle.WaitAny(waits, 200) != 1)
                while (cap.GetNextPacketSize() > 0)
                {
                    IntPtr p = cap.GetBuffer(out int n, out var fl);
                    int m = Math.Min(n, Rate);
                    if ((fl & AudioClientBufferFlags.Silent) != 0) Array.Clear(buf, 0, m * 2);
                    else Marshal.Copy(p, buf, 0, m * 2);
                    cap.ReleaseBuffer(n);
                    _sink(buf.AsMemory(0, m * 2));
                }
            c.Stop();
        }
        catch (Exception e) { _error = e; }
        finally { _ready.Set(); }
    }

    public void Dispose() { _stop.Set(); _thread.Join(2000); }
}
