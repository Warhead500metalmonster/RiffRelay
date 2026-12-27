using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;
using RiffRelay.Audio;
using Xunit;

namespace RiffRelay.Tests;

public class AudioTests
{
    static double Cents(double a, double b) => 1200 * Math.Log2(a / b);

    [Theory]
    [InlineData(44100)] [InlineData(48000)] [InlineData(96000)]
    public void Tuner_finds_every_string_within_two_cents(int rate)
    {
        var rnd = new Random(1);
        foreach (var f0 in new[] { 41.2, 61.74, 82.41, 110, 146.83, 196, 246.94, 329.63, 659.26 })
            foreach (var cents in new[] { -40.0, 0, 25 })
            {
                double f = f0 * Math.Pow(2, cents / 1200);
                var x = new float[PitchDetector.SamplesNeeded(rate)];
                for (int h = 1; h <= 8; h++)
                    for (int i = 0; i < x.Length; i++) x[i] += (float)(0.1 / h * Math.Sin(2 * Math.PI * f * h * i / rate + h));
                for (int i = 0; i < x.Length; i++) x[i] += (float)((rnd.NextDouble() - 0.5) * 0.002);
                var got = PitchDetector.Detect(x, rate);
                Assert.NotNull(got);
                Assert.InRange(Cents(got.Value, f), -2, 2);
            }
    }

    [Fact]
    public void Tuner_is_silent_for_silence_and_noise()
    {
        var x = new float[PitchDetector.SamplesNeeded(44100)];
        Assert.Null(PitchDetector.Detect(x, 44100));
        var rnd = new Random(2);
        for (int i = 0; i < x.Length; i++) x[i] = (float)((rnd.NextDouble() - 0.5) * 0.1);
        Assert.Null(PitchDetector.Detect(x, 44100));
    }

    [Theory]
    [InlineData(60)] [InlineData(137)] [InlineData(240)]
    public void Metronome_keeps_time(int bpm)
    {
        var m = new Metronome { Bpm = bpm, Gain = 1 };
        var b = new float[48000 * 2 * 60];
        for (int o = 0; o < b.Length; o += 960) m.Read(MemoryMarshal.AsBytes(b.AsSpan(o, 960)));
        int n = 0, last = -99999;
        for (int i = 0; i < b.Length / 2; i++) if (Math.Abs(b[i * 2]) > 0.0005f) { if (i - last > 3000) n++; last = i; }
        Assert.InRange(n, bpm - 1, bpm + 1);
    }

    [Theory]
    [InlineData(44100, 48000, 441, 480, 200)]
    [InlineData(44100, 48000, 441, 480, -200)]
    [InlineData(44100, 44100, 441, 441, -100)]
    [InlineData(48000, 44100, 96, 441, 150)]
    public void Bridge_absorbs_clock_drift_without_dropouts(int inRate, int outRate, int inBlock, int outBlock, double ppm)
    {
        var br = new ClockBridge(inRate, outRate, inBlock, outBlock, 0.0015);
        var rnd = new Random(1);
        double trueIn = inRate * (1 + ppm * 1e-6), tIn = 0, tOut = 0.003, min = 1e9, max = 0;
        var i = new float[inBlock * 2]; var o = new float[outBlock * 2];
        while (tOut < 300)
        {
            double jIn = tIn + rnd.NextDouble() * 0.0005, jOut = tOut + rnd.NextDouble() * 0.0005;
            if (jIn <= jOut) { br.Push(i, (long)(jIn * Stopwatch.Frequency)); tIn += inBlock / trueIn; }
            else
            {
                br.Pull(o, (long)(jOut * Stopwatch.Frequency)); tOut += (double)outBlock / outRate;
                if (tOut > 60) { min = Math.Min(min, br.BufferedMs); max = Math.Max(max, br.BufferedMs); }
            }
        }
        Assert.Equal(0, br.Underruns + br.Resyncs);
        Assert.True(max - min < 1, $"tampon {min:F2}-{max:F2} ms");
        Assert.InRange(br.AdjustPpm, ppm - 30, ppm + 30);
    }

    static PracticeTrack Tone(double hz, int seconds)
    {
        var p = new short[44100 * seconds * 2];
        for (int i = 0; i < p.Length / 2; i++) p[i * 2] = p[i * 2 + 1] = (short)(8000 * Math.Sin(2 * Math.PI * hz * i / 44100) + 3000 * Math.Sin(4 * Math.PI * hz * i / 44100));
        return new(p, 44100);
    }

    static float[] Run(PracticeTrack t, double seconds)
    {
        var o = new float[(int)(seconds * 44100) * 2];
        for (int i = 0; i < o.Length; i += 882) t.Read(MemoryMarshal.AsBytes(o.AsSpan(i, Math.Min(882, o.Length - i))));
        return o;
    }

    [Theory]
    [InlineData(0.5)] [InlineData(0.75)] [InlineData(1.0)] [InlineData(1.2)]
    public void Practice_speed_changes_tempo_but_not_pitch(double speed)
    {
        var t = Tone(220, 20); t.Speed = speed; t.Playing = true;
        var o = Run(t, 6);
        Assert.InRange(t.Position, 6 * speed - 0.1, 6 * speed + 0.1);
        for (int s = 1; s < 5; s++)
        {
            var mono = new float[PitchDetector.SamplesNeeded(44100)];
            for (int i = 0; i < mono.Length; i++) mono[i] = o[(s * 44100 + i) * 2];
            Assert.InRange(Cents(PitchDetector.Detect(mono, 44100)!.Value, 220), -5, 5);
        }
        // Parça birleşimlerinde ses çukuru olmamalı.
        for (int w = 44100; w < o.Length - 2000; w += 1000) Assert.True(o.AsSpan(w, 1000).ToArray().Max() > 0.17, $"{w / 88200.0:F2}. sn'de ses düştü");
    }

    [Fact]
    public void Practice_region_repeats_and_song_end_stops()
    {
        var t = Tone(220, 5); t.Region = (1, 2); t.Position = 1; t.Playing = true;
        for (int i = 0; i < 30; i++) { Run(t, 0.2); Assert.InRange(t.Position, 0.95, 2.05); }
        Assert.True(t.Playing);
        t.Region = null; t.Position = 4.5; Run(t, 1);
        Assert.False(t.Playing); Assert.Equal(0, t.Position);
        Assert.All(Run(t, 0.1), v => Assert.Equal(0, v));
        t.Loop = true; t.Position = 4.8; t.Playing = true; Run(t, 1);
        Assert.True(t.Playing);
    }

    [Fact]
    public void Recorder_writes_playable_wav_and_mp3()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wav"); var mp3 = Path.ChangeExtension(path, ".mp3");
        try
        {
            using (var r = new WavRecorder(path, 44100))
            {
                var b = new float[882]; int n = 0;
                for (int k = 0; k < 200; k++) { for (int i = 0; i < 441; i++, n++) b[i * 2] = b[i * 2 + 1] = 0.5f * MathF.Sin(n * 0.05f); r.Push(b); Thread.Sleep(1); }
            }
            using (var w = new WaveFileReader(path)) { Assert.Equal(2.0, w.TotalTime.TotalSeconds, 2); Assert.Equal(44100, w.WaveFormat.SampleRate); }
            NAudio.MediaFoundation.MediaFoundationApi.Startup();
            using (var w = new WaveFileReader(path)) MediaFoundationEncoder.EncodeToMp3(w, mp3, 192000);
            var t = PracticeTrack.Load(mp3);
            Assert.InRange(t.Length, 1.9, 2.2);
        }
        finally { File.Delete(path); File.Delete(mp3); }
    }

    static float[] Feed(Looper l, Func<int, float> input, int from, int frames, int latency = 0)
    {
        var o = new float[frames * 2];
        for (int i = 0; i < frames; i++) o[i * 2] = o[i * 2 + 1] = input(from + i);
        for (int i = 0; i < o.Length; i += 882) l.Process(o.AsSpan(i, Math.Min(882, o.Length - i)), latency);
        return o;
    }

    [Fact]
    public void Looper_repeats_exactly_and_undo_removes_only_last_layer()
    {
        var l = new Looper(); l.Attach(44100);
        Feed(l, _ => 0, 0, 4410);
        l.Press(); Feed(l, i => 0.3f * MathF.Sin(i * 0.05f), 0, 44100); l.Press();
        Assert.Equal(LoopState.Playing, l.State); Assert.Equal(1.0, l.Time.Length, 3);
        Feed(l, _ => 0, 0, 44100);
        var a = Feed(l, _ => 0, 0, 44100); var b = Feed(l, _ => 0, 0, 44100);
        for (int i = 0; i < a.Length; i += 97) Assert.Equal(a[i], b[i], 4);
        Assert.InRange(a.Max(), 0.28f, 0.31f);
        for (int i = 2; i < a.Length; i += 2) Assert.True(Math.Abs(a[i] - a[i - 2]) < 0.03f, "tıkırtı");
        l.Press(); Feed(l, _ => 0.2f, 0, 44100); l.Press();
        Assert.Equal(2, l.Layers); Assert.True(Feed(l, _ => 0, 0, 44100).Max() > 0.45f);
        l.Undo();
        var c = Feed(l, _ => 0, 0, 44100);
        for (int i = 0; i < a.Length; i += 97) Assert.Equal(a[i], c[i], 4);
        l.PlayStop(); Feed(l, _ => 0, 0, 44100); Assert.True(Feed(l, _ => 0, 0, 4410).Max() < 1e-4);
        l.Clear(); Assert.Equal(LoopState.Empty, l.State); Assert.Null(l.Export());
    }

    [Fact]
    public void Looper_overdub_lands_where_the_player_heard_it()
    {
        // Oyuncu, döngüdeki 10000. karede duyduğu vuruşa 1900 kare gecikmeyle (ses yolu) eşlik ediyor.
        const int L = 1900; var l = new Looper(); l.Attach(44100);
        l.Press(); Feed(l, i => i == 10000 ? 0.5f : 0, 0, 44100); l.Press();
        l.Press(); Feed(l, i => i == 10000 + L ? 0.4f : 0, 0, 44100, L); l.Press();
        var x = l.Export()!.Value.Stereo;
        Assert.InRange(x[10000 * 2], 0.85f, 0.95f);
        Assert.True(Math.Abs(x[(10000 + L) * 2]) < 0.01f);
    }
}
