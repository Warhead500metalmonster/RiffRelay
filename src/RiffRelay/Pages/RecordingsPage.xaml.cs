using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RiffRelay.Audio;
using Microsoft.VisualBasic.FileIO;
using NAudio.Wave;

namespace RiffRelay.Pages;

public partial class RecordingsPage
{
    public sealed record Take(string Path, string Title, string Detail, string Length);

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    TakeSource? _src;
    SideOutput? _out;
    string? _path;
    bool _moving, _muted, _busy;

    public Func<string?> OutputId = () => null;
    public Func<string?> ActiveFile = () => null;
    public string Folder = "";

    Settings? _set;
    public event Action? Changed;

    public RecordingsPage() => InitializeComponent();

    public void Init(Settings s) { (s.RecordAll ? SrcAll : SrcGuitar).IsChecked = true; _set = s; ShowSource(); }
    void Src_Checked(object s, RoutedEventArgs e) { if (_set == null) return; _set.RecordAll = SrcAll.IsChecked == true; ShowSource(); Changed?.Invoke(); }
    void ShowSource() => SrcText.Text = _set!.RecordAll
        ? "Gitar, döngü, şarkı ve metronom birlikte, duyduğun ses ayarlarıyla kaydedilir."
        : "Gitar tek başına ve ses kolundan bağımsız kaydedilir.";

    public async void Refresh()
    {
        string folder = Folder; string? active = ActiveFile();
        var list = await Task.Run(() =>
        {
            var l = new List<Take>();
            try
            {
                foreach (var f in Files(folder).OrderByDescending(f => f.LastWriteTime).Take(300))
                {
                    if (f.FullName == active) continue;
                    string len = "?";
                    try { using var r = new WaveFileReader(f.FullName); len = Time((double)r.Length / r.WaveFormat.AverageBytesPerSecond); } catch { }
                    l.Add(new(f.FullName, System.IO.Path.GetFileNameWithoutExtension(f.Name),
                        $"{f.LastWriteTime.ToString("d MMMM, HH:mm", Tr)}   {Size(f.Length)}", len));
                }
            }
            catch { }
            return l;
        });
        List.ItemsSource = list;
        Empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Eski sürümlerin doğrudan Müzik klasörüne koyduğu kayıtlar da görünsün.
    static IEnumerable<FileInfo> Files(string folder)
    {
        var d = new DirectoryInfo(folder);
        IEnumerable<FileInfo> l = d.GetFiles("*.wav");
        return Program.Profile == null && d.Parent is { } p ? l.Concat(p.GetFiles("Gitar 20*.wav")) : l;
    }

    async void Mp3_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Take t) return;
        var btn = (Button)s; btn.IsEnabled = false;
        var target = System.IO.Path.ChangeExtension(t.Path, ".mp3");
        try
        {
            Say("MP3 hazırlanıyor…");
            await Task.Run(() =>
            {
                NAudio.MediaFoundation.MediaFoundationApi.Startup();
                using var r = new WaveFileReader(t.Path);
                MediaFoundationEncoder.EncodeToMp3(r, target, 192000);
            });
            Say($"MP3 hazır: {System.IO.Path.GetFileName(target)} ({Size(new FileInfo(target).Length)}). “Klasörü aç”tan ulaşabilirsin.");
        }
        catch (Exception x) { Log.Write("MP3: " + x); try { File.Delete(target); } catch { } Say("MP3 yapılamadı."); }
        finally { btn.IsEnabled = true; }
    }

    void Name_KeyDown(object s, System.Windows.Input.KeyEventArgs e)
    {
        var b = (TextBox)s;
        if (e.Key == System.Windows.Input.Key.Escape && b.DataContext is Take t) { b.Text = t.Title; System.Windows.Input.Keyboard.ClearFocus(); }
        else if (e.Key == System.Windows.Input.Key.Enter) System.Windows.Input.Keyboard.ClearFocus();
    }

    async void Name_Lost(object s, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        var b = (TextBox)s;
        if (b.DataContext is not Take t || b.Text.Trim() == t.Title) return;
        var name = string.Concat(b.Text.Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c))).Trim().TrimEnd('.');
        // Müzik klasöründeki eski kayıt da yeni klasöre taşınır, yoksa yeni adıyla listede görünmez.
        var target = System.IO.Path.Combine(Folder, name + ".wav");
        if (name.Length == 0) { b.Text = t.Title; return; }
        if (File.Exists(target)) { b.Text = t.Title; Say("Bu adda bir kayıt zaten var."); return; }
        if (_path == t.Path) await Stop();
        try { File.Move(t.Path, target); Say(null); }
        catch (Exception x) { b.Text = t.Title; Say("Adı değiştirilemedi: " + x.Message); return; }
        Refresh();
    }

    static string Size(long b) => b < 1048576 ? $"{Math.Max(1, b / 1024)} KB" : (b / 1048576.0).ToString("F1", Tr) + " MB";
    static string Time(double s) => TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    void Say(string? t) { Msg.Text = t ?? ""; Msg.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible; }

    async void Play_Click(object s, RoutedEventArgs e)
    {
        if (_busy || ((FrameworkElement)s).DataContext is not Take t) return;
        _busy = true;
        try
        {
            await Stop();
            if (OutputId() is not { } id) { Say("Çıkış aygıtı bulunamadı. Kulaklığını tak."); return; }
            TakeSource? src = null;
            try
            {
                src = new TakeSource(t.Path) { Gain = _muted ? 0 : 1 };
                var x = src;
                var o = await Task.Run(() => new SideOutput(id, x));
                o.Ended += err => Dispatcher.BeginInvoke(async () => { if (_out == o) { await Stop(); if (err != null) Say("Çıkış aygıtının bağlantısı kesildi."); } });
                (_src, _out, _path) = (src, o, t.Path);
                Seek.Maximum = Math.Max(0.1, src.Length);
                PlayName.Text = t.Title; PlayerBox.Visibility = Visibility.Visible; Say(null);
            }
            catch (Exception x) { src?.Dispose(); Say("Kayıt açılamadı: " + x.Message); }
        }
        finally { _busy = false; }
    }

    public async Task Stop()
    {
        var (o, r) = (_out, _src);
        (_out, _src, _path) = (null, null, null);
        PlayerBox.Visibility = Visibility.Collapsed;
        await Task.Run(() => { o?.Dispose(); r?.Dispose(); });
    }

    async void Stop_Click(object s, RoutedEventArgs e) => await Stop();

    void Seek_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (!_moving && _src != null) _src.Position = Seek.Value; }

    public void SetMuted(bool m) { _muted = m; if (_src != null) _src.Gain = m ? 0 : 1; }

    public void Tick()
    {
        if (_src == null) return;
        double p = _src.Position;
        _moving = true; Seek.Value = p; _moving = false;
        PosText.Text = $"{Time(p)} / {Time(_src.Length)}";
    }

    async void Delete_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not Take t) return;
        if (_path == t.Path) await Stop();
        try
        {
            FileSystem.DeleteFile(t.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            Say($"“{t.Title}” Geri Dönüşüm Kutusu'na taşındı.");
        }
        catch (Exception x) { Say("Silinemedi: " + x.Message); }
        Refresh();
    }

    void Folder_Click(object s, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Folder) { UseShellExecute = true });

    public void Shutdown() { _out?.Dispose(); _src?.Dispose(); }
}
