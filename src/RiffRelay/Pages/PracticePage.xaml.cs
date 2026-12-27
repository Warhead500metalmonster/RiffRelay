using System.IO;
using System.Windows;
using RiffRelay.Audio;

namespace RiffRelay.Pages;

public partial class PracticePage
{
    const string DefaultInfo = "Discord'da paylaşıyorsan arkadaşların şarkıyı da duyar. Kayda girmesi için Kayıtlar sayfasından “Çalan her şey”i seç.";
    Settings _set = new();
    PracticeTrack? _t;
    SideOutput? _out;
    string? _outId;
    double? _a;
    bool _busy, _muted, _loading = true;

    public Func<string?> OutputId = () => null;
    public event Action? Changed;

    public PracticePage()
    {
        InitializeComponent();
        View.Seek += s => { if (_t != null) _t.Position = s; };
    }

    public void Init(Settings s)
    {
        _set = s; TrackVol.Value = Math.Clamp(s.TrackVolume, 0, 100); LoopSwitch.IsChecked = s.TrackLoop;
        _loading = false; Apply();
        if (s.LastTrack != null && File.Exists(s.LastTrack)) _ = Open(s.LastTrack, true);
    }

    void Apply()
    {
        TrackVolText.Text = $"%{_set.TrackVolume:F0}";
        if (_t == null) return;
        _t.Gain = _muted ? 0 : (float)Math.Pow(_set.TrackVolume / 100, 2);
        _t.Speed = Math.Round(SpeedSlider.Value) / 100;
        _t.Loop = _set.TrackLoop;
    }

    public void SetMuted(bool m) { _muted = m; Apply(); }

    async void Open_Click(object s, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Şarkı seç", Filter = "Ses dosyaları|*.mp3;*.wav;*.m4a;*.flac;*.wma;*.aac|Tüm dosyalar|*.*" };
        if (d.ShowDialog(Window.GetWindow(this)) == true) await Open(d.FileName, false);
    }

    async void Page_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) await Open(f[0], false);
    }

    async Task Open(string path, bool quiet)
    {
        if (_busy) return;
        _busy = true; OpenBtn.IsEnabled = false;
        try
        {
            if (!quiet) Info.Text = "Şarkı açılıyor…";
            var (t, peaks) = await Task.Run(() => { var x = PracticeTrack.Load(path); return (x, x.Overview(600)); });
            await CloseOutput();
            _t = t; _a = null; Apply();
            TrackName.Text = Path.GetFileNameWithoutExtension(path);
            View.Set(peaks, t.Length);
            PlayBtn.IsEnabled = ABtn.IsEnabled = BBtn.IsEnabled = true;
            Info.Text = DefaultInfo;
            if (_set.LastTrack != path) { _set.LastTrack = path; Changed?.Invoke(); }
        }
        catch (Exception x)
        {
            Log.Write("Şarkı açılamadı: " + x.Message);
            if (!quiet) Info.Text = x is NotSupportedException ? x.Message : "Bu dosya açılamadı. MP3 ya da WAV dene.";
        }
        finally { _busy = false; OpenBtn.IsEnabled = true; }
    }

    public bool HasTrack => _t != null;
    public bool Playing => _t?.Playing == true;
    public string Title => TrackName.Text;
    public string Clock => _t is { } t ? $"{Time(t.Position)} / {Time(t.Length)}" : "";
    public float TakePeak() => _t?.TakePeak() ?? 0;
    public void SetVolume(double v) => TrackVol.Value = v;
    void Play_Click(object s, RoutedEventArgs e) => TogglePlay();

    public async void TogglePlay()
    {
        if (_t is not { } t || _busy) return;
        if (t.Playing) { t.Playing = false; return; }
        if (_out == null && !await OpenOutput()) return;
        t.Playing = true;
    }

    async Task<bool> OpenOutput()
    {
        if (OutputId() is not { } id) { Info.Text = "Çıkış aygıtı bulunamadı. Kulaklığını tak."; return false; }
        _busy = true;
        try
        {
            var t = _t!;
            var o = await Task.Run(() => new SideOutput(id, t));
            o.Ended += _ => Dispatcher.BeginInvoke(async () =>
            {
                if (_out != o) return;
                t.Playing = false; await CloseOutput();
                Info.Text = "Çıkış aygıtının bağlantısı kesildiği için şarkı durdu.";
            });
            _out = o; _outId = id; Info.Text = DefaultInfo;
            return true;
        }
        catch (Exception x) { Log.Write("Şarkı çalınamadı: " + x.Message); Info.Text = "Ses açılamadı. Çıkış aygıtını kontrol et."; return false; }
        finally { _busy = false; }
    }

    async Task CloseOutput() { var o = _out; _out = null; if (o != null) await Task.Run(o.Dispose); }

    void A_Click(object s, RoutedEventArgs e)
    {
        if (_t == null) return;
        _a = _t.Position; _t.Region = null;
        LoopText.Text = $"A {Time(_a.Value)}. Şimdi bitişte B'ye bas.";
    }

    void B_Click(object s, RoutedEventArgs e)
    {
        if (_t == null) return;
        double a = _t.Region?.A ?? _a ?? 0, b = _t.Position;
        _t.Region = (a, b);
        LoopText.Text = _t.Region is { } r ? $"{Time(r.A)} – {Time(r.B)} tekrarlanıyor" : "B, A'dan sonra olmalı.";
    }

    void Clear_Click(object s, RoutedEventArgs e) { if (_t != null) _t.Region = null; _a = null; LoopText.Text = ""; }

    void Speed_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (SpeedText != null) SpeedText.Text = $"%{SpeedSlider.Value:F0}"; Apply2(); }
    void Vol_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (_loading) return; _set.TrackVolume = TrackVol.Value; Apply(); Changed?.Invoke(); }
    void Loop_Changed(object s, RoutedEventArgs e) { if (_loading) return; _set.TrackLoop = LoopSwitch.IsChecked == true; Apply(); Changed?.Invoke(); }
    void Apply2() { if (!_loading) Apply(); }

    static string Time(double s) => TimeSpan.FromSeconds(s).ToString(@"m\:ss");

    public async void Tick()
    {
        if (_t is not { } t) return;
        bool play = t.Playing;
        var content = play ? "Duraklat" : "Çal";
        if ((string)PlayBtn.Content != content)
        {
            PlayBtn.Content = content;
            PlayBtn.Background = play ? Draw.Amber : Draw.Raised;
            PlayBtn.Foreground = (System.Windows.Media.Brush)FindResource(play ? "Ink" : "Fg");
        }
        if (IsVisible)
        {
            ClearBtn.IsEnabled = t.Region != null || _a != null;
            TimeText.Text = $"{Time(t.Position)} / {Time(t.Length)}";
            View.Update(t.Position, t.Region, _a);
        }
        if (play && _out != null && !_busy && OutputId() is { } id && id != _outId) { await CloseOutput(); if (!await OpenOutput()) t.Playing = false; }
    }

    public void Shutdown() => _out?.Dispose();
}
