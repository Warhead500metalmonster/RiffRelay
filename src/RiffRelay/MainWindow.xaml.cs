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
    bool _barMetro, _saveSoon, _want, _busy, _loading = true, _closing;
    volatile bool _dirty = true;
    long _retryAt, _listenAt, _clipUntil, _noteUntil, _roughFrom;
    readonly long[] _dropAt = new long[3];
    AudioEngine? _roughFor;
    Action? _warnDo;
    string? _fault;
    bool? _listen;
    int _frame, _loggedDrops, _sweeps;
    long _sweepAt;
    double _maxPause, _sumPause;

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Clamp(_set.Width ?? Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(_set.Height ?? Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        Topmost = _set.TopMost;
        (_set.Language switch { "tr" => LangTr, "en" => LangEn, _ => LangAuto }).IsChecked = true;
        TopSwitch.IsChecked = _set.TopMost; KeySwitch.IsChecked = _set.GlobalMuteKey; UpdSwitch.IsChecked = _set.AutoUpdate; AutoSwitch.IsChecked = _set.AutoStart;
        VersionText.Text = $"RiffRelay {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        (_set.Mode switch { LatencyMode.Dusuk => ModeLow, LatencyMode.Normal => ModeNormal, _ => ModeSafe }).IsChecked = true;
        RestorePosition();
        Metro.Loop = LoopPage.Loop; Metro.EngineRunning = () => _engine != null;
        LoopPage.Init(_set); LoopPage.Changed += () => _saveSoon = true;
        Tuner.Init(_set); Metro.Init(_set); Practice.Init(_set);
        Takes.Init(_set); Takes.Changed += () => _saveSoon = true;
        Takes.Folder = LoopPage.Folder = MusicFolder;
        ChLoop.VolumeChanged += v => { _set.LoopVolume = v; _saveSoon = true; ApplyGain(); };
        ChLoop.MuteChanged += m => { _set.LoopMuted = m; _saveSoon = true; ApplyGain(); ShowMixer(); };
        Takes.OutputId = Metro.OutputId = Practice.OutputId = () => ResolveOutput()?.Id;
        Takes.ActiveFile = () => _engine?.Recorder?.Path;
        Tuner.Changed += () => { _saveSoon = true; ApplyGain(); };
        Metro.Changed += () => { _saveSoon = true; ShowMixer(); };
        Practice.Changed += () => { _saveSoon = true; ShowMixer(); };
        ChGuitar.VolumeChanged += v => { _set.Volume = v; _saveSoon = true; ApplyGain(); };
        ChGuitar.MuteChanged += m => { _set.GuitarMuted = m; _saveSoon = true; ApplyGain(); ShowMixer(); };
        ChTrack.VolumeChanged += v => Practice.SetVolume(v);
        ChTrack.MuteChanged += m => { _set.TrackMuted = m; _saveSoon = true; ShowMute(); };
        ChMetro.VolumeChanged += v => Metro.SetVolume(v);
        ChMetro.MuteChanged += m => { _set.MetroMuted = m; _saveSoon = true; ShowMute(); };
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
        L.Changed += Relabel; ShowTitles();
        UpdText.Text = _upd.Installed ? "" : L.T("Bu kopya kurulu değil.");
        _updTimer.Tick += async (_, _) => { _updTimer.Interval = TimeSpan.FromHours(4); if (_set.AutoUpdate && _upd.Installed) await _upd.Check(); };
        _updTimer.Start();
        Loaded += async (_, _) => await Update();
        Closing += (_, _) => { Shutdown(); if (_set.AutoUpdate) _upd.ApplyOnExit(); };
    }

    // Başlık çubuğu uygulamayla aynı renkte olsun (Windows 11).
    void DarkTitleBar()
    {
        int color = 0x0E0C0B; // BGR
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 35, ref color, 4);
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object s, RoutedEventArgs e) => Close();
    void Window_StateChanged(object? s, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        // Windows, büyütülmüş pencereyi kenarlık kadar ekranın dışına taşırır.
        Shell.Margin = new Thickness(max ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0);
        MaxBtn.Content = max ? "\uE923" : "\uE922";
    }

    // ---- Sayfalar ----

    void Nav_Checked(object s, RoutedEventArgs e)
    {
        foreach (var (nav, page) in new (RadioButton, UIElement)[] { (NavPlay, PagePlay), (NavTuner, PageTuner), (NavMetro, PageMetro), (NavPractice, PagePractice), (NavLoop, PageLoop), (NavTakes, Takes), (NavHelp, PageHelp), (NavSet, PageSet) })
            page.Visibility = nav == s ? Visibility.Visible : Visibility.Collapsed;
        if (s == NavTakes) Takes.Refresh();
        ApplyGain();
    }

    void Keys_Down(object s, KeyEventArgs e)
    {
        if (e.IsRepeat) { e.Handled = e.Key == Key.Space && NavLoop.IsChecked == true; return; } // basılı tutulan boşluk odaktaki düğmeye de basmasın
        if (e.Key == Key.F2) Start_Click(s, e);
        else if (e.Key == Key.F3) Mute_Click(s, e);
        else if (e.Key == Key.F4) Rec_Click(s, e);
        else if (e.Key == Key.Space && NavLoop.IsChecked == true) LoopPage.Press();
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

    void Lang_Checked(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _set.Language = s == LangTr ? "tr" : s == LangEn ? "en" : null;
        _set.Save(); L.Set(_set.Language);
    }

    void ShowTitles()
    {
        ChGuitar.Title = L.T("Gitar"); ChLoop.Title = L.T("Döngü"); ChTrack.Title = L.T("Eşlik"); ChMetro.Title = L.T("Ritim");
    }

    // Dil değişti: XAML metinleri kendiliğinden yenilenir, koddan yazılanları burada yenile.
    void Relabel()
    {
        ShowTitles(); ShowMute(); SetHotKey(); ShowUpdate();
        if (!_upd.Installed) UpdText.Text = L.T("Bu kopya kurulu değil.");
        Note(null);
        Tuner.Relabel(); Metro.Relabel(); Practice.Relabel(); LoopPage.Relabel(); Takes.Relabel();
        _dirty = true;
    }

    // ---- Her yerden sustur (Ctrl+Shift+F3) ----

    void SetHotKey()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        UnregisterHotKey(h, 1);
        bool ok = !_set.GlobalMuteKey || RegisterHotKey(h, 1, 0x4000 | 2 | 4, 0x72);
        KeyText.Text = ok ? L.T("Oyun ya da Discord öndeyken de çalışır.") : L.T("Bu tuşları başka bir program kullanıyor, çalışmayacak.");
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
        UpdateBtn.Content = L.F("{0} sürümüne geç", v);
        UpdateBtn.ToolTip = L.T("Uygulama birkaç saniyeliğine kapanıp yeni sürümle açılır.");
    }

    async void Check_Click(object s, RoutedEventArgs e) => await _upd.Check();
    void News_Click(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo(Updater.RepoUrl + "/releases") { UseShellExecute = true });

    void Update_Click(object s, RoutedEventArgs e)
    {
        if (_engine?.Recorder != null) { Note(L.T("Önce kaydı bitir, sonra güncelle.")); return; }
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
            var ins = _snap.Inputs.Select(d => new Item(d.Id, d.ShortName, d)).ToList();
            var cur = ResolveInput();
            if (cur == null) ins.Insert(0, new(_set.InputId, _set.InputId == null ? L.T("Pocket Master (takılı değil)") : L.F("{0} (takılı değil)", _set.InputName), null));
            InputBox.ItemsSource = ins;
            InputBox.SelectedItem = cur == null ? ins[0] : ins.First(i => i.Id == cur.Id);

            var def = _snap.Outputs.FirstOrDefault(d => d.Id == _snap.DefaultOutputId);
            var outs = new List<Item> { new(null, L.F("Windows varsayılanı: {0}", def?.ShortName ?? L.T("yok")), null) };
            outs.AddRange(_snap.Outputs.Select(d => new Item(d.Id, d.ShortName, d)));
            var o = ResolveOutput();
            if (_set.OutputId != null && o == null) outs.Add(new(_set.OutputId, L.F("{0} (takılı değil)", _set.OutputName), null));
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
                var en = new AudioEngine(opt) { Loop = LoopPage.Loop };
                ApplyGain();
                try
                {
                    // Açılıştan kalan nesneleri ses başlamadan temizle: çalarken gelen ilk bellek temizliği
                    // yoksa 8-12 ms sürüyor ve duyulur bir kesinti yapıyordu.
                    await Task.Run(() => { GC.Collect(2, GCCollectionMode.Forced, true, true); en.Start(); });
                    _engine = en; _running = opt; _fault = null;
                    // Köprü ilk yarım saniye sessizdir; en uzun süren ilk temizlikler o arada bitsin.
                    for (int n = 0; n < 3; n++) { GC.Collect(1, GCCollectionMode.Forced, true); await Task.Delay(40); }
                    _sweepAt = Environment.TickCount64 + 1000;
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
        0x88890004 or 0x88890026 => L.T("Ses aygıtının bağlantısı kesildi."),
        0x8889000A => L.T("Ses aygıtını şu anda başka bir program tek başına kullanıyor. O programı kapat."),
        0x80070005 => L.T("Windows mikrofon iznini vermiyor. Ayarlar > Gizlilik ve güvenlik > Mikrofon bölümünden masaüstü uygulamalarına izin ver."),
        0x80070490 => L.T("Ses aygıtı bulunamadı."),
        _ => e is TimeoutException or NotSupportedException ? e.Message : L.F("Ses aygıtı açılamadı ({0:X8}).", e.HResult)
    };

    // Bellek temizliği sırasında canlı ses bekler. Birikip 10-20 ms sürmesine izin vermek yerine
    // saniyede bir, birikmeden yapılır; her biri 1 ms'nin çok altında kalır.
    void SweepMemory()
    {
        long now = Environment.TickCount64;
        if (now < _sweepAt) return;
        _sweepAt = now + 1000;
        GC.Collect(++_sweeps % 20 == 0 ? 1 : 0, GCCollectionMode.Forced, true);
        if (Program.Profile == null) return;
        double ms = GC.GetGCMemoryInfo(GCKind.Any).PauseDurations[0].TotalMilliseconds;
        _maxPause = Math.Max(_maxPause, ms); _sumPause += ms;
        if (_sweeps % 30 == 0) { Log.Write($"Temizlik: {_sweeps} kez, ortalama {_sumPause / 30:F2} ms, en uzun {_maxPause:F2} ms, toplam GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}"); _maxPause = _sumPause = 0; }
    }

    static string Short(string s) => s.Length <= 30 ? s : s[..28].TrimEnd() + "…";

    void ShowState(DeviceInfo? i, DeviceInfo? o)
    {
        bool run = _engine != null;
        StartBtn.Content = _want ? L.T("Durdur") : L.T("Başlat"); StartBtn.Tag = _want ? "\uEE95" : "\uF5B0";
        StartBtn.Look(_want ? "Big" : "Primary");
        bool rec = _engine?.Recorder != null;
        int drops = _engine?.Dropouts ?? 0;
        bool rough = Rough(drops) && run && !rec && !LoopPage.Capturing && _set.Mode != LatencyMode.Guvenli;

        string? warn = null, act = null; _warnDo = OpenDevices;
        if (i == null)
            warn = (_set.InputId == null ? L.T("Pocket Master bulunamadı. USB kablosunu tak") : L.T("Seçtiğin giriş takılı değil. Geri tak")) +
                   (_want ? L.T("; ses kendiliğinden devam edecek.") : L.T(" ya da listeden başka bir giriş seç."));
        else if (o == null) warn = L.T("Çıkış aygıtı bulunamadı. Kulaklığı tak ya da listeden başka bir çıkış seç.");
        else if (_want && !run) warn = (_fault ?? L.T("Ses başlatılıyor.")) + L.T(" Tekrar deneniyor…");
        else if (_listen == true) { warn = L.T("“Bu aygıtı dinle” açık, ses çift geliyor. Açılan pencerede bu girişe çift tıkla, Dinle sekmesindeki işareti kaldır."); act = L.T("Ses ayarını aç"); _warnDo = OpenSound; }
        else if (new DeviceInfo("", o.Name).IsPocketMaster) warn = L.T("Çıkış olarak Pocket Master seçili. Kulaklığın bilgisayara takılıysa listeden onu seç.");
        else if (rough) { warn = L.T("Ses takılıyor. Gecikmeyi biraz artırmak düzeltir."); act = L.T("Düzelt"); _warnDo = SaferMode; }
        if (warn != null) { WarnText.Text = warn; WarnBtn.Content = act ?? L.T("Aygıt seç"); WarnBtn.Visibility = _warnDo == OpenDevices && NavSet.IsChecked == true ? Visibility.Collapsed : Visibility.Visible; }
        WarnBox.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;

        StatusText.Text = run ? (_set.Muted ? L.T("Susturuldu") : _set.GuitarMuted ? L.T("Gitar sessiz") : TunerMuting ? L.T("Akort için sessiz") : L.T("Çalışıyor")) : _want ? L.T("Aygıt bekleniyor…") : L.T("Durduruldu");
        StatusDot.Fill = (Brush)FindResource(run && CurrentGain > 0 ? "Green" : run || _want ? "Warn" : "Dim");

        PathText.Text = i == null || o == null ? L.T("Aygıt seç") : $"{Short(i.DeviceName)}  →  {Short(o.DeviceName)}";
        TopLat.Text = run ? $"{_engine!.EstimatedLatencyMs:F0} ms" : "";
        LatText.Text = run ? $"{_engine!.EstimatedLatencyMs:F0} ms" : "";
        if (drops > _loggedDrops && _engine is { } q)
            Log.Write($"Kesinti: tampon {q.Bridge!.Underruns}, atlama {q.Bridge.Resyncs}, geç {q.LateWakes}; {q.InRate}/{q.InPeriod} -> {q.OutRate}/{q.OutPeriod}; GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, en uzun duraklama {GC.GetGCMemoryInfo().PauseDurations[0].TotalMilliseconds:F1} ms");
        _loggedDrops = drops;
        if (run) SweepMemory();
        DropText.Text = drops == 0 ? L.T("Ses takılırsa Normal'i ya da Güvenli'yi seç.") : L.F("{0} kısa kesinti oldu. Artıyorsa sonraki ayarı seç.", drops);

        RecBtn.IsEnabled = run;
        RecBtn.Content = rec ? L.T("Kaydı bitir") : L.T("Kaydet"); RecBtn.Tag = rec ? "\uEE95" : "\uEA3B";
        BarBpm.Text = $"{_set.Bpm:F0} BPM"; BarPattern.Text = Metro.PatternName;
        BarTrack.Content = Practice.Playing ? "\uF8AE" : "\uF5B0";
        BarTrackName.Text = Practice.HasTrack ? Practice.Title : L.T("Şarkı seçilmedi"); BarTrackTime.Text = Practice.HasTrack ? Practice.Clock : L.T("Seçmek için bas");
        RecBtn.Look(rec ? "Danger" : "Record");
        RecTime.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        RecTime.Text = rec ? _engine!.Recorder!.Duration.ToString(@"hh\:mm\:ss") : "";
        ChGuitar.Detail = i?.DeviceName ?? L.T("Takılı değil"); ChLoop.Detail = LoopPage.Status; ChMetro.Detail = $"{BarBpm.Text}, {BarPattern.Text}"; ChTrack.Detail = BarTrackName.Text;
        Ui.SetLive(NavMetro, Metro.Running); Ui.SetLive(NavPractice, Practice.Playing); Ui.SetLive(NavLoop, run && LoopPage.Active);
        if (NoteBox.Visibility == Visibility.Visible && Environment.TickCount64 > _noteUntil) Note(null);
        // Kayıt sırasında aygıt/gecikme değişirse kayıt bölünür.
        InputBox.IsEnabled = OutputBox.IsEnabled = ModeLow.IsEnabled = ModeNormal.IsEnabled = ModeSafe.IsEnabled = !rec;
    }

    // Son yarım dakikada en az üç ayrı kesinti: ses gerçekten takılıyor. Başlangıçtaki ilk saniyeler sayılmaz.
    bool Rough(int drops)
    {
        long now = Environment.TickCount64;
        if (_engine != _roughFor) { _roughFor = _engine; _roughFrom = now + 5000; Array.Clear(_dropAt); }
        if (drops > _loggedDrops && now > _roughFrom) { _dropAt[0] = _dropAt[1]; _dropAt[1] = _dropAt[2]; _dropAt[2] = now; }
        return _dropAt[0] > 0 && now - _dropAt[0] < 30000;
    }

    // Kapalı listede tekerlek aygıtı değiştirmesin, sayfayı kaydırsın.
    void Device_Wheel(object s, MouseWheelEventArgs e)
    {
        if (((ComboBox)s).IsDropDownOpen) return;
        e.Handled = true; PageSet.ScrollToVerticalOffset(PageSet.VerticalOffset - e.Delta);
    }

    void OpenDevices() { NavSet.IsChecked = true; PageSet.ScrollToTop(); }
    void OpenSound() => Sound_Click(this, new RoutedEventArgs());
    void SaferMode() => (_set.Mode == LatencyMode.Dusuk ? ModeNormal : ModeSafe).IsChecked = true;
    void Warn_Click(object s, RoutedEventArgs e) => _warnDo?.Invoke();
    void Device_Click(object s, RoutedEventArgs e) => OpenDevices();

    void Note(string? text, bool takes = false, bool stay = false)
    {
        RecText.Text = text ?? ""; NoteBtn.Visibility = takes ? Visibility.Visible : Visibility.Collapsed;
        NoteBox.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _noteUntil = stay ? long.MaxValue : Environment.TickCount64 + 8000;
    }
    void NoteClose_Click(object s, RoutedEventArgs e) => Note(null);
    void Note_Click(object s, RoutedEventArgs e) { Note(null); NavTakes.IsChecked = true; }

    // ---- Düğmeler ----

    async void Start_Click(object s, RoutedEventArgs e)
    {
        _want = !_want; _fault = null; _retryAt = 0;
        while (_busy) await Task.Delay(20);
        await Update();
    }

    bool TunerMuting => _set.TunerMute && NavTuner.IsChecked == true;
    void ApplyGain()
    {
        LoopPage.Loop.GuitarGain = CurrentGain;
        LoopPage.Loop.LoopGain = _set.Muted || _set.LoopMuted || TunerMuting ? 0 : (float)(_set.LoopVolume / 100);
    }
    float CurrentGain => _set.Muted || _set.GuitarMuted || TunerMuting ? 0 : (float)(_set.Volume / 100);

    void Mute_Click(object s, RoutedEventArgs e)
    {
        _set.Muted = !_set.Muted; _set.Save();
        ApplyGain();
        ShowMute();
    }

    void ShowMute()
    {
        Metro.SetMuted(_set.Muted || _set.MetroMuted); Takes.SetMuted(_set.Muted); Practice.SetMuted(_set.Muted || _set.TrackMuted);
        ShowMixer();
        MuteBtn.Content = _set.Muted ? L.T("Sesi aç") : L.T("Sustur"); MuteBtn.Tag = _set.Muted ? "\uE74F" : "\uE767";
        MuteBtn.Look(_set.Muted ? "BigMuted" : "Big");
    }

    void ShowMixer()
    {
        ChGuitar.Show(Math.Clamp(_set.Volume, 0, 200), _set.GuitarMuted);
        ChLoop.Show(Math.Clamp(_set.LoopVolume, 0, 200), _set.LoopMuted);
        ChTrack.Show(_set.TrackVolume, _set.TrackMuted);
        ChMetro.Show(_set.MetroVolume, _set.MetroMuted);
    }

    void BarMetro_Click(object s, RoutedEventArgs e) => Metro.Toggle();
    void BarTrack_Click(object s, RoutedEventArgs e) { if (Practice.HasTrack) Practice.TogglePlay(); else NavPractice.IsChecked = true; }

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
            var path = Path.Combine(MusicFolder, L.F("{0} {1:yyyy-MM-dd HH-mm-ss}.wav", _set.RecordAll ? L.T("Karışım") : L.T("Gitar"), DateTime.Now));
            try { await Task.Run(() => en.StartRecording(path, _set.RecordAll)); Note(null); }
            catch (Exception x) { Note(L.T("Kayıt başlatılamadı: ") + x.Message); }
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
        // Kayıtlar sayfasındayken yeni kayıt zaten listede görünür.
        if (r.Error != null || early || NavTakes.IsChecked != true) Note(
        r.Error != null ? L.F("{0} Kaydedilen kısım: {1}", r.Error, Path.GetFileName(r.Path))
        : (early ? L.T("Bağlantı kesildiği için kayıt burada bitti. ") : L.T("Kaydedildi: ")) + $"{Path.GetFileName(r.Path)} ({r.Duration:mm\\:ss})", true, stay: early || r.Error != null);
        if (NavTakes.IsChecked == true) Takes.Refresh();
    }

    void Sound_Click(object s, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true });

    // ---- Seviye göstergesi ----

    void DrawMeters()
    {
        var (l, r, o) = _engine?.TakePeaks() ?? default;
        var (pg, pl) = LoopPage.Loop.TakePeaks();
        float mt = Metro.TakePeak(), tr = Practice.TakePeak();
        if (PagePlay.IsVisible) { Meter.Push(l, r); ChGuitar.Push(pg); ChLoop.Push(pl); ChMetro.Push(mt); ChTrack.Push(tr); }
        if (PageTuner.IsVisible && ++_frame % 2 == 0) Tuner.Tick(_engine);
        Metro.Tick(); Takes.Tick(); Practice.Tick(); LoopPage.Tick(_engine != null);
        if (_barMetro != Metro.Running)
        {
            _barMetro = Metro.Running;
            BarMetro.Foreground = _barMetro ? Draw.Amber : Draw.Fg;
        }
        long now = Environment.TickCount64;
        if (l >= 0.99f || r >= 0.99f) Clip(L.T("Ses patlıyor: Pocket Master'ı kıs"));
        else if (o > 1f) Clip(L.T("Ses patlıyor: mikserden kıs"));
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
