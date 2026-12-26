using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RiffRelay.Audio;
using NAudio.CoreAudioApi;

namespace RiffRelay;

public partial class MainWindow : Window
{
    sealed record Item(string? Id, string Label, DeviceInfo? Device) { public override string ToString() => Label; }

    readonly Settings _set = Settings.Load();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _meter = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly MMDeviceEnumerator _enum = new();
    readonly MMDeviceNotificationClient _notify;

    readonly Updater _upd = new();
    readonly DispatcherTimer _updTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    AudioEngine? _engine;
    EngineOptions? _running;
    DeviceSnapshot _snap = new([], [], null);
    bool _saveSoon, _want, _busy, _loading = true, _closing;
    volatile bool _dirty = true;
    long _retryAt, _listenAt, _clipUntil;
    string? _fault;
    bool? _listen;
    int _frame, _loggedDrops, _gcs;

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(_set.Width ?? Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(_set.Height ?? Height, SystemParameters.WorkArea.Height);
        Topmost = _set.TopMost;
        TopSwitch.IsChecked = _set.TopMost; KeySwitch.IsChecked = _set.GlobalMuteKey; UpdSwitch.IsChecked = _set.AutoUpdate; AutoSwitch.IsChecked = _set.AutoStart;
        VersionText.Text = $"RiffRelay {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        VolSlider.Value = Math.Clamp(_set.Volume, 0, 200);
        (_set.Mode switch { LatencyMode.Dusuk => ModeLow, LatencyMode.Normal => ModeNormal, _ => ModeSafe }).IsChecked = true;
        RestorePosition();
        Tuner.Init(_set); Metro.Init(_set); Practice.Init(_set);
        Takes.Folder = MusicFolder;
        Takes.OutputId = Metro.OutputId = Practice.OutputId = () => ResolveOutput()?.Id;
        Takes.ActiveFile = () => _engine?.Recorder?.Path;
        Tuner.Changed += () => { _saveSoon = true; ApplyGain(); };
        Metro.Changed += () => _saveSoon = true;
        Practice.Changed += () => _saveSoon = true;
        _upd.Changed += ShowUpdate;
        NavPlay.IsChecked = true;
        ShowMute();

        _notify = _enum.CreateNotificationClient(false);
        _notify.DeviceStateChanged += (_, _) => _dirty = true;
        _notify.DeviceAdded += (_, _) => _dirty = true;
        _notify.DeviceRemoved += (_, _) => _dirty = true;
        _notify.DefaultDeviceChanged += (_, _) => _dirty = true;

        _loading = false;
        _tick.Tick += async (_, _) => await Update();
        _meter.Tick += (_, _) => DrawMeters();
        _tick.Start(); _meter.Start();
        _want = _set.AutoStart || Program.Resume;
        SourceInitialized += (_, _) =>
        {
            DarkTitleBar();
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)!.AddHook(HotKeyHook);
            SetHotKey();
        };
        UpdText.Text = _upd.Installed ? "" : "Bu kopya kurulu değil.";
        _updTimer.Tick += async (_, _) => { _updTimer.Interval = TimeSpan.FromHours(4); if (_set.AutoUpdate && _upd.Installed) await _upd.Check(); };
        _updTimer.Start();
        Loaded += async (_, _) => await Update();
        Closing += (_, _) => { Shutdown(); if (_set.AutoUpdate) _upd.ApplyOnExit(); };
    }

    // Başlık çubuğu uygulamayla aynı renkte olsun (Windows 11).
    void DarkTitleBar()
    {
        int color = 0x100D0C; // BGR
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 35, ref color, 4);
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    // ---- Sayfalar ----

    void Nav_Checked(object s, RoutedEventArgs e)
    {
        foreach (var (nav, page) in new (RadioButton, UIElement)[] { (NavPlay, PagePlay), (NavTuner, PageTuner), (NavMetro, PageMetro), (NavPractice, PagePractice), (NavTakes, Takes), (NavHelp, PageHelp), (NavSet, PageSet) })
            page.Visibility = nav == s ? Visibility.Visible : Visibility.Collapsed;
        if (s == NavTakes) Takes.Refresh();
        ApplyGain();
    }

    void Keys_Down(object s, KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        if (e.Key == Key.F2) Start_Click(s, e);
        else if (e.Key == Key.F3) Mute_Click(s, e);
        else if (e.Key == Key.F4) Rec_Click(s, e);
        else return;
        e.Handled = true;
    }

    void Switch_Click(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _set.AutoStart = AutoSwitch.IsChecked == true;
        Topmost = _set.TopMost = TopSwitch.IsChecked == true;
        _set.GlobalMuteKey = KeySwitch.IsChecked == true;
        _set.AutoUpdate = UpdSwitch.IsChecked == true;
        if (s == KeySwitch) SetHotKey();
        _set.Save();
    }

    // ---- Her yerden sustur (Ctrl+Shift+F3) ----

    void SetHotKey()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        UnregisterHotKey(h, 1);
        bool ok = !_set.GlobalMuteKey || RegisterHotKey(h, 1, 0x4000 | 2 | 4, 0x72);
        KeyText.Text = ok ? "Oyun ya da Discord öndeyken de çalışır." : "Bu tuşları başka bir program kullanıyor, çalışmayacak.";
    }

    IntPtr HotKeyHook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && w == 1) { Mute_Click(this, new RoutedEventArgs()); handled = true; }
        return 0;
    }
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

    // ---- Güncelleme ----

    void ShowUpdate()
    {
        UpdText.Text = _upd.Status;
        var v = _upd.Installed ? _upd.ReadyVersion : null;
        UpdateBtn.Visibility = v == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateBtn.Content = $"{v} sürümüne geç";
        UpdateBtn.ToolTip = "Uygulama birkaç saniyeliğine kapanıp yeni sürümle açılır.";
    }

    async void Check_Click(object s, RoutedEventArgs e) => await _upd.Check();
    void News_Click(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Updater.RepoUrl + "/releases") { UseShellExecute = true });

    void Update_Click(object s, RoutedEventArgs e)
    {
        if (_engine?.Recorder != null) { RecText.Text = "Önce kaydı bitir, sonra güncelle."; return; }
        bool resume = _want;
        Shutdown();
        try { _upd.ApplyAndRestart(resume); }
        catch (Exception x) { Log.Write("Güncelleme kurulamadı: " + x.Message); }
        Application.Current.Shutdown();
    }

    void RestorePosition()
    {
        if (_set.Left is double l && _set.Top is double t &&
            l >= SystemParameters.VirtualScreenLeft - 50 && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            t >= SystemParameters.VirtualScreenTop - 5 && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        { WindowStartupLocation = WindowStartupLocation.Manual; Left = l; Top = t; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    // ---- Aygıt seçimi ----

    // Aynı aygıt başka USB girişine takılınca kimliği değişir, adı "2- ..." olabilir.
    static string Norm(string n) => Regex.Replace(n, @"\(\d+- ", "(");

    DeviceInfo? ResolveInput()
    {
        if (_set.InputId == null) return _snap.Inputs.FirstOrDefault(d => d.IsPocketMaster);
        return Match(_snap.Inputs, _set.InputId, _set.InputName);
    }

    DeviceInfo? ResolveOutput() => _set.OutputId == null
        ? _snap.Outputs.FirstOrDefault(d => d.Id == _snap.DefaultOutputId)
        : Match(_snap.Outputs, _set.OutputId, _set.OutputName);

    static DeviceInfo? Match(IReadOnlyList<DeviceInfo> l, string id, string? name) =>
        l.FirstOrDefault(d => d.Id == id) ?? l.FirstOrDefault(d => name != null && Norm(d.Name) == Norm(name));

    void FillLists()
    {
        _loading = true;
        try
        {
            var ins = _snap.Inputs.Select(d => new Item(d.Id, d.Name, d)).ToList();
            var cur = ResolveInput();
            if (cur == null) ins.Insert(0, new(_set.InputId, _set.InputId == null ? "Pocket Master (takılı değil)" : $"{_set.InputName} (takılı değil)", null));
            InputBox.ItemsSource = ins;
            InputBox.SelectedItem = cur == null ? ins[0] : ins.First(i => i.Id == cur.Id);

            var def = _snap.Outputs.FirstOrDefault(d => d.Id == _snap.DefaultOutputId);
            var outs = new List<Item> { new(null, $"Windows varsayılanı: {def?.Name ?? "yok"}", null) };
            outs.AddRange(_snap.Outputs.Select(d => new Item(d.Id, d.Name, d)));
            var o = ResolveOutput();
            if (_set.OutputId != null && o == null) outs.Add(new(_set.OutputId, $"{_set.OutputName} (takılı değil)", null));
            OutputBox.ItemsSource = outs;
            OutputBox.SelectedItem = _set.OutputId == null ? outs[0] : outs.First(i => i.Id == (o?.Id ?? _set.OutputId));
        }
        finally { _loading = false; }
    }

    async void Input_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || InputBox.SelectedItem is not Item { Device: { } d }) return;
        bool pocketHere = _snap.Inputs.Any(x => x.IsPocketMaster);
        (_set.InputId, _set.InputName) = d.IsPocketMaster ? (null, null) : (d.Id, d.Name);
        _set.InputOverPocket = !d.IsPocketMaster && pocketHere;
        await SettingChanged(true);
    }

    async void Output_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loading || OutputBox.SelectedItem is not Item i) return;
        if (i.Id != null && i.Device == null) return;
        (_set.OutputId, _set.OutputName) = (i.Id, i.Device?.Name);
        await SettingChanged(true);
    }

    async void Mode_Checked(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _set.Mode = s == ModeLow ? LatencyMode.Dusuk : s == ModeNormal ? LatencyMode.Normal : LatencyMode.Guvenli;
        await SettingChanged(false);
    }

    async Task SettingChanged(bool relist)
    {
        _set.Save(); _fault = null; _retryAt = 0; _listenAt = 0;
        if (relist) _dirty = true;
        await Update();
    }

    // ---- Ana döngü: istenen durum ile gerçek durumu eşitler ----

    async Task Update()
    {
        if (_busy || _closing) return;
        _busy = true;
        try
        {
            if (_dirty && !InputBox.IsDropDownOpen && !OutputBox.IsDropDownOpen)
            {
                _dirty = false;
                var snap = await Task.Run(Devices.Snapshot);
                if (_closing) return;
                _snap = snap;
                // Pocket Master takıldıysa ve kullanıcı bilerek başkasını seçmediyse ona dön.
                if (_set.InputId != null && !_set.InputOverPocket && !_want && _snap.Inputs.Any(d => d.IsPocketMaster))
                    (_set.InputId, _set.InputName) = (null, null);
                FillLists();
            }

            var i = ResolveInput(); var o = ResolveOutput();
            var opt = i != null && o != null ? new EngineOptions(i.Id, o.Id, _set.Mode) { Demo = Program.Demo } : null;

            if (_engine?.Fault is { } f)
            {
                Log.Write("Ses kesildi: " + f.Message);
                _fault = Explain(f);
                _dirty = true; _retryAt = Environment.TickCount64 + 700;
                await StopEngine(true);
            }
            else if (_engine != null && (!_want || opt != _running)) await StopEngine(_want);

            if (_want && _engine == null && opt != null && !_closing && Environment.TickCount64 >= _retryAt)
            {
                var en = new AudioEngine(opt) { Gain = CurrentGain };
                try
                {
                    // Açılıştan kalan nesneleri ses başlamadan temizle: çalarken gelen ilk bellek temizliği
                    // yoksa 8-12 ms sürüyor ve duyulur bir kesinti yapıyordu.
                    await Task.Run(() => { GC.Collect(2, GCCollectionMode.Forced, true, true); en.Start(); });
                    en.Gain = CurrentGain;
                    _engine = en; _running = opt; _fault = null;
                }
                catch (Exception e)
                {
                    Log.Write("Ses açılamadı: " + e);
                    _fault = Explain(e); _dirty = true; _retryAt = Environment.TickCount64 + 2000;
                }
                if (_closing) { en.Dispose(); return; }
            }

            if (i != null && Environment.TickCount64 >= _listenAt)
            {
                _listenAt = Environment.TickCount64 + 3000;
                _listen = await Task.Run(() => Devices.IsListenEnabled(i.Id));
            }
            else if (i == null) _listen = null;

            if (_saveSoon && Mouse.LeftButton == MouseButtonState.Released) { _saveSoon = false; _set.Save(); }
            CheckRecorder();
            ShowState(i, o);
        }
        finally { _busy = false; }
    }

    async Task StopEngine(bool unexpected)
    {
        var en = _engine; _engine = null; _running = null;
        if (en == null) return;
        var rec = en.Recorder;
        await Task.Run(en.Dispose);
        if (rec != null) RecordingDone(rec, unexpected);
    }

    static string Explain(Exception e) => (uint)e.HResult switch
    {
        0x88890004 or 0x88890026 => "Ses aygıtının bağlantısı kesildi.",
        0x8889000A => "Ses aygıtını şu anda başka bir program tek başına kullanıyor. O programı kapat.",
        0x80070005 => "Windows mikrofon iznini vermiyor. Ayarlar > Gizlilik ve güvenlik > Mikrofon bölümünden masaüstü uygulamalarına izin ver.",
        0x80070490 => "Ses aygıtı bulunamadı.",
        _ => e is TimeoutException or NotSupportedException ? e.Message : $"Ses aygıtı açılamadı ({e.HResult:X8})."
    };

    void ShowState(DeviceInfo? i, DeviceInfo? o)
    {
        bool run = _engine != null;
        StartBtn.Content = _want ? "Durdur" : "Başlat";
        StartBtn.Background = (Brush)FindResource(_want ? "Raised" : "Amber");
        StartBtn.Foreground = (Brush)FindResource(_want ? "Fg" : "Ink");

        string? warn = null;
        if (i == null)
            warn = (_set.InputId == null ? "Pocket Master bulunamadı. USB kablosunu tak" : "Seçtiğin giriş takılı değil. Geri tak") +
                   (_want ? "; ses kendiliğinden devam edecek." : " ya da listeden başka bir giriş seç.");
        else if (o == null) warn = "Çıkış aygıtı bulunamadı. Kulaklığı tak ya da listeden başka bir çıkış seç.";
        else if (_want && !run) warn = (_fault ?? "Ses başlatılıyor.") + " Tekrar deneniyor…";
        else if (_listen == true) warn = "“Bu aygıtı dinle” açık: ses çift gelir. Ayarlar sayfasındaki “Ses ayarını aç” düğmesine bas, bu girişe çift tıkla, Dinle sekmesinde kutunun işaretini kaldır.";
        else if (new DeviceInfo("", o.Name).IsPocketMaster) warn = "Çıkış olarak Pocket Master seçili. Kulaklığın bilgisayara takılıysa listeden onu seç.";
        if (warn != null) WarnText.Text = warn;
        WarnBox.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;

        StatusText.Text = run ? (_set.Muted ? "Susturuldu" : TunerMuting ? "Akort için sessiz" : "Çalışıyor") : _want ? "Aygıt bekleniyor…" : "Durduruldu";
        StatusDot.Fill = (Brush)FindResource(run && CurrentGain > 0 ? "Green" : run || _want ? "Amber" : "Dim");

        LatText.Text = run ? $"{_engine!.EstimatedLatencyMs:F0} ms" : "–";
        int drops = _engine?.Dropouts ?? 0;
        if (drops > _loggedDrops && _engine is { } q)
            Log.Write($"Kesinti: tampon {q.Bridge!.Underruns}, atlama {q.Bridge.Resyncs}, geç {q.LateWakes}; {q.InRate}/{q.InPeriod} -> {q.OutRate}/{q.OutPeriod}; GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, en uzun duraklama {GC.GetGCMemoryInfo().PauseDurations[0].TotalMilliseconds:F1} ms");
        _loggedDrops = drops;
        if (Program.Profile != null && GC.CollectionCount(0) != _gcs) { _gcs = GC.CollectionCount(0); Log.Write($"GC {_gcs}: {GC.GetGCMemoryInfo().PauseDurations[0].TotalMilliseconds:F1} ms"); }
        DropText.Text = drops == 0 ? "Ses takılırsa Normal'i, yine takılırsa Güvenli'yi seç."
            : $"Başlattığından beri {drops} kısa kesinti oldu. Artıyorsa bir sonraki ayarı seç.";

        bool rec = _engine?.Recorder != null;
        RecBtn.IsEnabled = run;
        RecBtn.Content = rec ? "Kaydı bitir" : "Kaydet";
        RecBtn.Background = rec ? (Brush)FindResource("Red") : (Brush)FindResource("Raised");
        RecTime.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        RecTime.Text = rec ? _engine!.Recorder!.Duration.ToString(@"hh\:mm\:ss") : "";
        // Kayıt sırasında aygıt/gecikme değişirse kayıt bölünür.
        InputBox.IsEnabled = OutputBox.IsEnabled = ModeLow.IsEnabled = ModeNormal.IsEnabled = ModeSafe.IsEnabled = !rec;
    }

    // ---- Düğmeler ----

    async void Start_Click(object s, RoutedEventArgs e)
    {
        _want = !_want; _fault = null; _retryAt = 0;
        while (_busy) await Task.Delay(20);
        await Update();
    }

    bool TunerMuting => _set.TunerMute && NavTuner.IsChecked == true;
    void ApplyGain() { if (_engine != null) _engine.Gain = CurrentGain; }
    float CurrentGain => _set.Muted || TunerMuting ? 0 : (float)(_set.Volume / 100);

    void Vol_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolText == null) return;
        VolText.Text = $"%{VolSlider.Value:F0}";
        if (_loading) return;
        _set.Volume = VolSlider.Value; _saveSoon = true;
        ApplyGain();
    }

    void Mute_Click(object s, RoutedEventArgs e)
    {
        _set.Muted = !_set.Muted; _set.Save();
        ApplyGain();
        ShowMute();
    }

    void ShowMute()
    {
        Metro.SetMuted(_set.Muted); Takes.SetMuted(_set.Muted); Practice.SetMuted(_set.Muted);
        MuteBtn.Content = _set.Muted ? "Sesi aç" : "Sustur";
        MuteBtn.Background = _set.Muted ? (Brush)FindResource("Amber") : (Brush)FindResource("Raised");
        MuteBtn.Foreground = _set.Muted ? (Brush)FindResource("Ink") : (Brush)FindResource("Fg");
    }

    static string MusicFolder
    {
        get
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.Create), "RiffRelay" + (Program.Profile is { } p ? "-" + p : ""));
            try { Directory.CreateDirectory(f); } catch { }
            return f;
        }
    }

    async void Rec_Click(object s, RoutedEventArgs e)
    {
        var en = _engine;
        if (en == null) return;
        if (en.Recorder != null)
        {
            var r = await Task.Run(en.StopRecording);
            if (r != null) RecordingDone(r, false);
        }
        else
        {
            var path = Path.Combine(MusicFolder, $"Gitar {DateTime.Now:yyyy-MM-dd HH-mm-ss}.wav");
            try { en.StartRecording(path); RecText.Text = "Kaydediliyor: " + Path.GetFileName(path); }
            catch (Exception x) { RecText.Text = "Kayıt başlatılamadı: " + x.Message; }
        }
        await Update();
    }

    void CheckRecorder()
    {
        if (_engine?.Recorder is { Error: not null })
            RecordingDone(_engine.StopRecording()!, true);
    }

    void RecordingDone(WavRecorder r, bool early)
    {
        RecText.Text =
        r.Error != null ? $"{r.Error} Kaydedilen kısım: {Path.GetFileName(r.Path)}"
        : (early ? "Bağlantı kesildiği için kayıt burada bitti. " : "Kaydedildi: ") + $"{Path.GetFileName(r.Path)} ({r.Duration:mm\\:ss})";
        if (NavTakes.IsChecked == true) Takes.Refresh();
    }

    void Sound_Click(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true });

    // ---- Seviye göstergesi ----

    void DrawMeters()
    {
        var (l, r, o) = _engine?.TakePeaks() ?? default;
        if (PagePlay.IsVisible) Meter.Push(l, r);
        Wave.Push(Math.Max(l, r));
        if (PageTuner.IsVisible && ++_frame % 2 == 0) Tuner.Tick(_engine);
        Metro.Tick(); Takes.Tick(); Practice.Tick();
        long now = Environment.TickCount64;
        if (l >= 0.99f || r >= 0.99f) Clip("SES PATLIYOR! Pocket Master'ı kıs");
        else if (o > 1f) Clip("SES PATLIYOR! Sağ alttan sesi kıs");
        if (now > _clipUntil && ClipBox.Visibility == Visibility.Visible) ClipBox.Visibility = Visibility.Hidden;

        void Clip(string t) { ClipText.Text = t; ClipBox.Visibility = Visibility.Visible; _clipUntil = now + 2000; }
    }

    void Shutdown()
    {
        if (_closing) return;
        _closing = true;
        _tick.Stop(); _meter.Stop(); _updTimer.Stop();
        if (WindowState == WindowState.Normal) { _set.Left = Left; _set.Top = Top; _set.Width = ActualWidth; _set.Height = ActualHeight; }
        _set.Save();
        Metro.Shutdown(); Takes.Shutdown(); Practice.Shutdown();
        _engine?.Dispose();
        _notify.Dispose(); _enum.Dispose();
    }
}
