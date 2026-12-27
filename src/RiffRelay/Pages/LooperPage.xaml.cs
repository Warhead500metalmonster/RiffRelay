using System.IO;
using System.Windows;
using System.Windows.Media;
using NAudio.Wave;
using RiffRelay.Audio;

namespace RiffRelay.Pages;

public partial class LooperPage
{
    const string Hint = "Boşluk tuşuna bas ve çal, bitince tekrar bas: döngü dönmeye başlar. Bir daha basarsan üstüne kaydeder. Discord'da paylaşıyorsan arkadaşların da duyar.";
    public Looper Loop { get; } = new();
    public string Folder = "";
    LoopState? _shown;
    bool _running, _undo, _busy;
    int _layers;

    public LooperPage() { InitializeComponent(); LoopInfo.Text = Hint; }

    public void Press()
    {
        if (!_running) { LoopInfo.Text = "Önce sol alttan Başlat'a bas."; return; }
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
        var path = Path.Combine(Folder, $"Döngü {DateTime.Now:yyyy-MM-dd HH-mm-ss}.wav");
        try
        {
            await Task.Run(() =>
            {
                using var w = new WaveFileWriter(path, new WaveFormat(x.Rate, 16, 2));
                var b = new short[x.Stereo.Length];
                for (int i = 0; i < b.Length; i++) b[i] = (short)Math.Clamp(x.Stereo[i] * 32768f, -32768, 32767);
                w.WriteSamples(b, 0, b.Length);
            });
            LoopInfo.Text = $"Kayıtlara eklendi: {Path.GetFileNameWithoutExtension(path)}";
        }
        catch (Exception x2) { Log.Write("Döngü: " + x2); LoopInfo.Text = "Döngü kaydedilemedi."; }
        finally { _busy = false; }
    }

    public void Tick(bool running)
    {
        var st = Loop.State; int layers = Loop.Layers; bool undo = Loop.CanUndo;
        if (st != _shown || running != _running || undo != _undo || layers != _layers)
        {
            (_shown, _running, _undo, _layers) = (st, running, undo, layers);
            bool has = st is not (LoopState.Empty or LoopState.Recording);
            LoopMain.Content = st switch { LoopState.Empty => "Döngü kaydet", LoopState.Recording => "Döngüyü kapat", LoopState.Overdub => "Katı bitir", _ => "Üstüne kaydet" };
            LoopMain.Tag = st is LoopState.Recording or LoopState.Overdub ? "\uE73E" : "\uEA3B";
            bool rec = st is LoopState.Recording or LoopState.Overdub;
            LoopMain.Background = rec ? Draw.Red : Draw.Amber;
            LoopMain.Foreground = (Brush)FindResource(rec ? "Fg" : "Ink");
            LoopStop.Content = st == LoopState.Stopped ? "Çal" : "Durdur"; LoopStop.Tag = st == LoopState.Stopped ? "\uF5B0" : "\uEE95";
            LoopStop.IsEnabled = has && running; LoopUndo.IsEnabled = undo; LoopSave.IsEnabled = has; LoopClear.IsEnabled = st != LoopState.Empty;
            LoopStatus.Text = st switch
            {
                LoopState.Empty => "Döngü yok", LoopState.Recording => "Kaydediliyor", LoopState.Overdub => $"{layers}. kat kaydediliyor",
                LoopState.Stopped => $"Durdu, {layers} kat", _ => running ? $"Dönüyor, {layers} kat" : "Başlat bekleniyor"
            };
        }
        if (!IsVisible) return;
        var (p, len) = Loop.Time;
        var t = $"{(st == LoopState.Stopped ? len : p):F1}";
        if (LoopTime.Text != t) LoopTime.Text = t;
        Ring.Show(st == LoopState.Recording ? p / Looper.MaxSeconds : len > 0 ? p / len : 0, st is LoopState.Recording or LoopState.Overdub, st == LoopState.Empty);
    }
}
