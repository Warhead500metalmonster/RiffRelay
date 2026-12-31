using System.Windows;
using System.Windows.Controls;
using RiffRelay.Audio;

namespace RiffRelay.Pages;

public partial class TunerPage
{
    (string Note, int Oct)[] Std => Tuning.All[Math.Clamp(_set.Tuning, 0, Tuning.All.Length - 1)].Strings;
    readonly TextBlock[] _names = new TextBlock[6];
    readonly Border[] _chips = new Border[6];
    readonly List<double> _recent = [];
    Settings _set = new();
    float[] _buf = [];
    bool _busy;
    long _lastHeard;
    double? _hz;

    public event Action? Changed;

    public TunerPage()
    {
        InitializeComponent();
        for (int i = 0; i < 6; i++)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(_names[i] = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = L.F("{0}. tel", 6 - i), Style = (Style)FindResource("Label"), FontSize = 12 });
            _chips[i] = new Border { Child = sp, CornerRadius = new(6), Margin = new(4, 0, 4, 0), Padding = new(0, 6, 0, 8), BorderThickness = new(2), BorderBrush = System.Windows.Media.Brushes.Transparent, Background = Draw.Raised };
            Strings.Children.Add(_chips[i]);
        }
    }

    public void Init(Settings s) { _set = s; MuteSwitch.IsChecked = s.TunerMute; TuningBox.ItemsSource = Tuning.All; TuningBox.SelectedIndex = Math.Clamp(s.Tuning, 0, Tuning.All.Length - 1); ShowA4(); ShowStrings(); }
    public void Relabel()
    {
        int k = TuningBox.SelectedIndex; TuningBox.ItemsSource = null; TuningBox.ItemsSource = Tuning.All; TuningBox.SelectedIndex = k;
        for (int i = 0; i < 6; i++) ((TextBlock)((StackPanel)_chips[i].Child).Children[1]).Text = L.F("{0}. tel", 6 - i);
        AdviceText.Text = "";
    }
    void ShowStrings() { for (int i = 0; i < 6; i++) _names[i].Text = Std[i].Note; }
    void Tuning_Changed(object s, SelectionChangedEventArgs e) { if (TuningBox.SelectedIndex < 0) return; _set.Tuning = TuningBox.SelectedIndex; ShowStrings(); Changed?.Invoke(); }
    void ShowA4() => A4Text.Text = $"{_set.A4:F0} Hz";

    void A4_Click(object s, RoutedEventArgs e)
    {
        _set.A4 = Math.Clamp(_set.A4 + int.Parse((string)((Button)s).Tag), 415, 466);
        ShowA4(); Changed?.Invoke();
    }

    void Mute_Click(object s, RoutedEventArgs e) { _set.TunerMute = MuteSwitch.IsChecked == true; Changed?.Invoke(); }

    public async void Tick(AudioEngine? en)
    {
        if (_busy) return;
        if (en == null || en.InRate == 0) { _hz = null; Clear(L.T("Önce aşağıdan Başlat'a bas")); return; }
        _busy = true;
        try
        {
            int need = PitchDetector.SamplesNeeded(en.InRate), rate = en.InRate;
            if (_buf.Length != need) _buf = new float[need];
            double? hz = en.Tap.CopyLatest(_buf) ? await Task.Run(() => PitchDetector.Detect(_buf, rate)) : null;
            Show(hz);
        }
        finally { _busy = false; }
    }

    void Show(double? hz)
    {
        long now = Environment.TickCount64;
        if (hz is double h)
        {
            if (_recent.Count > 0 && Math.Abs(1200 * Math.Log2(h / _recent[^1])) > 80) _recent.Clear();
            _recent.Add(h);
            if (_recent.Count > 7) _recent.RemoveAt(0);
            if (_recent.Count < 2) return;
            _hz = _recent.Order().ElementAt(_recent.Count / 2);
            _lastHeard = now;
        }
        else if (now - _lastHeard > 2500) { _hz = null; _recent.Clear(); Clear(L.T("Bir tele tek başına vur")); return; }
        if (_hz is not double f) return;

        bool live = now - _lastHeard < 400;
        var n = Note.FromHz(f, _set.A4);
        bool ok = Math.Abs(n.Cents) <= 4;
        NoteText.Text = n.Name; OctText.Text = n.Octave.ToString();
        NoteText.Foreground = !live ? Draw.Dim : ok ? Draw.Green : Draw.Fg;
        Scale.Show(n.Cents, live);
        AdviceText.Text = ok ? L.T("Akort tamam") : n.Cents < 0 ? L.T("Pes: teli biraz sık") : L.T("Tiz: teli biraz gevşet");
        AdviceText.Foreground = ok ? Draw.Green : Draw.Warn;
        HzText.Text = $"{f:F1} Hz   {(Math.Abs(n.Cents) < 0.5 ? "" : n.Cents < 0 ? "−" : "+")}{Math.Abs(n.Cents):F0} cent";
        int near = Enumerable.Range(0, 6).FirstOrDefault(i => Std[i].Note == n.Name && Std[i].Oct == n.Octave, -1);
        for (int i = 0; i < 6; i++) _chips[i].BorderBrush = i == near ? (ok ? Draw.Green : Draw.Warn) : System.Windows.Media.Brushes.Transparent;
    }

    void Clear(string advice)
    {
        if (AdviceText.Text == advice) return;
        NoteText.Text = "–"; NoteText.Foreground = Draw.Dim; OctText.Text = ""; HzText.Text = " ";
        AdviceText.Text = advice; AdviceText.Foreground = Draw.Dim;
        Scale.Show(null, false);
        foreach (var c in _chips) c.BorderBrush = System.Windows.Media.Brushes.Transparent;
    }
}
