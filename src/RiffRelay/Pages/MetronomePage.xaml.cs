using System.Windows;
using System.Windows.Controls;
using RiffRelay.Audio;

namespace RiffRelay.Pages;

public partial class MetronomePage
{
    readonly List<long> _taps = [];
    Metronome _m = new();
    SideOutput? _out;
    string? _outId;
    Settings _set = new();
    bool _loading = true, _muted, _busy;
    int _shown = -2;

    public Func<string?> OutputId = () => null;
    public event Action? Changed;
    public Func<bool> EngineRunning = () => false;
    public Looper? Loop;
    bool _on, _inEngine;
    public bool Running => _on;
    public string PatternName => L.T(Selected?.Name ?? "Metronom");

    public MetronomePage() { InitializeComponent(); ShowButton(); }

    public void Init(Settings s)
    {
        _set = s;
        foreach (int b in new[] { 1, 2, 3, 4, 5, 6, 7 })
        {
            var r = new RadioButton { Content = b.ToString(), Style = (Style)FindResource("Seg"), IsChecked = b == s.Beats };
            r.Checked += (_, _) => { _set.Beats = _m.BeatsPerBar = b; ShowPattern(); Changed?.Invoke(); };
            BeatsGrid.Children.Add(r);
        }
        for (int k = 0; k < Groove.All.Length; k++)
        {
            int n = k;
            var r = new RadioButton { Content = L.T(Groove.All[k]?.Name ?? "Metronom"), Style = (Style)FindResource("Seg"), GroupName = "Groove", IsChecked = k == s.Groove };
            r.Checked += (_, _) => { _set.Groove = n; Apply(); ShowPattern(); Changed?.Invoke(); };
            GrooveGrid.Children.Add(r);
        }
        BpmSlider.Value = Math.Clamp(s.Bpm, 30, 260); MetroVol.Value = Math.Clamp(s.MetroVolume, 0, 100);
        _loading = false;
        Apply(); ShowPattern();
    }

    Groove? Selected => Groove.All[Math.Clamp(_set.Groove, 0, Groove.All.Length - 1)];

    void Apply()
    {
        _m.Groove = Selected; BeatsPanel.Visibility = Selected == null ? Visibility.Visible : Visibility.Hidden; // davullar hep 4 vuruş
        _m.Bpm = (float)_set.Bpm; _m.BeatsPerBar = _set.Beats;
        _m.Gain = _muted ? 0 : (float)Math.Pow(_set.MetroVolume / 100, 2);
        BpmText.Text = $"{_set.Bpm:F0}"; MetroVolText.Text = L.Pct(_set.MetroVolume);
    }

    public void SetMuted(bool m) { _muted = m; Apply(); }

    void ShowPattern() { Steps.Set(Selected, _set.Beats); _shown = -2; }

    void Bpm_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _set.Bpm = Math.Round(BpmSlider.Value); Apply(); Changed?.Invoke();
    }
    void Vol_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _set.MetroVolume = MetroVol.Value; Apply(); Changed?.Invoke();
    }
    void Step_Click(object s, RoutedEventArgs e) => BpmSlider.Value = _set.Bpm + int.Parse((string)((Button)s).Tag);

    void Tap_Click(object s, RoutedEventArgs e)
    {
        long now = Environment.TickCount64;
        if (_taps.Count > 0 && now - _taps[^1] > 2000) _taps.Clear();
        _taps.Add(now);
        if (_taps.Count > 6) _taps.RemoveAt(0);
        if (_taps.Count >= 3) BpmSlider.Value = Math.Clamp(60000.0 * (_taps.Count - 1) / (_taps[^1] - _taps[0]), 30, 260);
    }

    public void Relabel()
    {
        for (int k = 0; k < Groove.All.Length; k++) ((RadioButton)GrooveGrid.Children[k]).Content = L.T(Groove.All[k]?.Name ?? "Metronom");
        ShowButton(); Info.Say(null); Apply(); Steps.InvalidateVisual();
    }

    public float TakePeak() => _m.TakePeak();
    public void SetVolume(double v) => MetroVol.Value = v;
    void Toggle_Click(object s, RoutedEventArgs e) => Toggle();

    public async void Toggle()
    {
        if (Running) { await Stop(); return; }
        await Start();
    }

    async Task Start()
    {
        if (_busy) return;
        if (OutputId() == null) { Info.Say(L.T("Çıkış aygıtı bulunamadı. Kulaklığını tak.")); return; }
        _m = new Metronome(); Apply();
        _on = true; Info.Say(null);
        await Route();
        ShowButton();
    }

    // Gitar çalışıyorsa ritim onun saatinde üretilir ki döngüyle kaymasın; yoksa kendi akışından çalar.
    async Task Route()
    {
        _busy = true;
        try
        {
            var old = _out; _out = null; _outId = null;
            _inEngine = EngineRunning();
            if (_inEngine) { if (old != null) await Task.Run(old.Dispose); Loop!.SetRhythm(_on ? _m : null); return; }
            Loop!.SetRhythm(null);
            if (old != null) await Task.Run(old.Dispose);
            if (!_on || OutputId() is not { } id) return;
            var m = _m;
            var o = await Task.Run(() => new SideOutput(id, m));
            o.Ended += _ => Dispatcher.BeginInvoke(async () => { if (_out == o) { await Stop(); Info.Say(L.T("Çıkış aygıtının bağlantısı kesildiği için ritim durdu.")); } });
            _out = o; _outId = id;
        }
        catch (Exception x) { Log.Write("Ritim: " + x.Message); _on = false; Info.Say(L.T("Ritim sesi açılamadı. Çıkış aygıtını kontrol et.")); }
        finally { _busy = false; ShowButton(); }
    }

    public async Task Stop()
    {
        _on = false;
        ShowButton();
        Loop?.SetRhythm(null);
        var o = _out; _out = null;
        if (o != null) await Task.Run(o.Dispose);
    }

    void ShowButton()
    {
        MetroBtn.Content = Running ? L.T("Ritmi durdur") : L.T("Ritmi başlat"); MetroBtn.Tag = Running ? "\uEE95" : "\uF5B0";
        MetroBtn.Look(Running ? "Big" : "Primary");
    }

    public async void Tick()
    {
        // Gitar başladı/durdu ya da çıkış değişti: ritim de oraya geçsin.
        if (_on && !_busy && (EngineRunning() != _inEngine || !_inEngine && OutputId() is { } id && id != _outId)) await Route();
        int b = Running ? _m.CurrentBeat : -1;
        if (b == _shown) return;
        _shown = b;
        Steps.Beat(b);
    }

    public void Shutdown() => _out?.Dispose();
}
