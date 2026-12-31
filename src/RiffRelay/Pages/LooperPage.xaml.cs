using System.IO;
using System.Windows;
using NAudio.Wave;
using RiffRelay.Audio;

namespace RiffRelay.Pages;

public partial class LooperPage
{
    static string Hint => L.T("Boşluk tuşu ana düğmeyle aynı işi yapar: bas ve çal, bitince yine bas. Sonraki basışlar üstüne kat ekler.");
    public Looper Loop { get; } = new();
    public string Folder = "";
    LoopState? _shown;
    bool _running, _undo, _busy;
    int _layers;

    Settings? _set;
    bool _closing, _off;
    public event Action? Changed;
    public void Init(Settings s) { SyncSwitch.IsChecked = Loop.Sync = s.LoopSync; _set = s; }
    void Sync_Changed(object s, RoutedEventArgs e) { if (_set == null) return; Loop.Sync = _set.LoopSync = SyncSwitch.IsChecked == true; Changed?.Invoke(); }

    public void Relabel() { _shown = null; LoopInfo.Text = Hint; }

    public LooperPage() { InitializeComponent(); LoopInfo.Text = Hint; }

    public void Press()
    {
        if (!_running) { LoopInfo.Text = L.T("Önce sol alttan Başlat'a bas."); return; }
        LoopInfo.Text = Hint; Loop.Press();
    }

    void Main_Click(object s, RoutedEventArgs e) => Press();
    void Stop_Click(object s, RoutedEventArgs e) => Loop.PlayStop();
    void Undo_Click(object s, RoutedEventArgs e) => Loop.Undo();
    void Clear_Click(object s, RoutedEventArgs e) => Loop.Clear();

    async void Save_Click(object s, RoutedEventArgs e)
    {
        if (_busy || Loop.Export() is not { } x) return;
        _busy = true;
        var path = Path.Combine(Folder, L.F("Döngü {0:yyyy-MM-dd HH-mm-ss}.wav", DateTime.Now));
        try
        {
            await Task.Run(() =>
            {
                using var w = new WaveFileWriter(path, new WaveFormat(x.Rate, 24, 2));
                for (int i = 0; i < x.Stereo.Length; i++) w.WriteSample(Math.Clamp(x.Stereo[i], -1f, 0.9999999f));
            });
            LoopInfo.Text = L.F("Kayıtlara eklendi: {0}", Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception x2) { Log.Write("Döngü: " + x2); LoopInfo.Text = L.T("Döngü kaydedilemedi."); }
        finally { _busy = false; }
    }

    /// <summary>Döngüye yazılıyor; ses şimdi yeniden başlatılırsa çalınan kaybolur.</summary>
    public bool Capturing => Loop.State is LoopState.Armed or LoopState.Recording or LoopState.Overdub;
    public bool Active => Loop.State is not (LoopState.Empty or LoopState.Stopped);
    public string Status => Loop.State == LoopState.Empty ? L.T("Döngü yok") : LoopStatus.Text;

    public void Tick(bool running)
    {
        var st = Loop.State; int layers = Loop.Layers; bool undo = Loop.CanUndo, closing = Loop.Closing, off = Loop.OutOfSync;
        if (st != _shown || running != _running || undo != _undo || layers != _layers || closing != _closing || off != _off)
        {
            (_shown, _running, _undo, _layers, _closing, _off) = (st, running, undo, layers, closing, off);
            bool has = st is not (LoopState.Empty or LoopState.Recording or LoopState.Armed);
            LoopMain.Content = st switch { LoopState.Empty => L.T("Döngü kaydet"), LoopState.Armed or LoopState.Waiting => L.T("Vazgeç"), LoopState.Recording => L.T("Döngüyü kapat"), LoopState.Overdub => L.T("Katı bitir"), _ => L.T("Üstüne kaydet") };
            LoopMain.Tag = st is LoopState.Armed or LoopState.Waiting ? "\uE711" : st is LoopState.Recording or LoopState.Overdub ? "\uE73E" : "\uEA3B";
            bool rec = st is LoopState.Recording or LoopState.Overdub;
            LoopMain.Look(rec ? "Danger" : "Primary");
            LoopStop.Content = st == LoopState.Stopped ? L.T("Çal") : L.T("Durdur"); LoopStop.Tag = st == LoopState.Stopped ? "\uF5B0" : "\uEE95";
            LoopStop.IsEnabled = has && running; LoopMain.IsEnabled = running && !closing; LoopUndo.IsEnabled = undo; LoopSave.IsEnabled = has; LoopClear.IsEnabled = st != LoopState.Empty;
            LoopStatus.Text = st switch
            {
                LoopState.Empty => running ? L.T("Döngü yok") : L.T("Önce sol alttan Başlat'a bas."), LoopState.Armed => L.T("Ölçü başı bekleniyor"), LoopState.Waiting => L.T("Ölçü başında çalacak"),
                LoopState.Recording => closing ? L.T("Ölçü tamamlanınca dönecek") : L.T("Kaydediliyor"), LoopState.Overdub => L.F("{0}. kat kaydediliyor", layers),
                LoopState.Stopped => L.F("Durdu, {0} kat", layers), _ => off ? L.T("Ritmin hızı değişti, döngü uymuyor") : running ? L.F("Dönüyor, {0} kat", layers) : L.T("Başlat bekleniyor")
            };
        }
        if (!IsVisible) return;
        var (p, len) = Loop.Time;
        var t = $"{(st == LoopState.Stopped ? len : p):F1}";
        if (LoopTime.Text != t) LoopTime.Text = t;
        Ring.Show(st == LoopState.Recording ? p / Looper.MaxSeconds : len > 0 ? p / len : 0, st is LoopState.Recording or LoopState.Overdub, st == LoopState.Empty);
    }
}
