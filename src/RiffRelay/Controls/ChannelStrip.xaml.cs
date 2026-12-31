using System.Windows;
using System.Windows.Automation;

namespace RiffRelay.Controls;

/// <summary>Mikser kanalı: fader, seviye göstergesi ve sessiz düğmesi.</summary>
public partial class ChannelStrip
{
    bool _setting, _muted;
    public event Action<double>? VolumeChanged;
    public event Action<bool>? MuteChanged;

    public ChannelStrip() => InitializeComponent();

    public string Title
    {
        get => TitleText.Text;
        set { TitleText.Text = value; AutomationProperties.SetName(Fader, L.F("{0} seviyesi", value)); AutomationProperties.SetName(MuteToggle, L.F("{0} kanalını sessize al", value)); }
    }
    /// <summary>Kanalda ne olduğu: tempo, şarkı adı, döngü durumu.</summary>
    public string Detail { set => DetailText.Text = value; }
    public double Maximum { get => Fader.Maximum; set => Fader.Maximum = Scale.Maximum = value; }

    /// <summary>Olay üretmeden gösterir (başka sayfadan değiştiğinde).</summary>
    public void Show(double volume, bool muted)
    {
        _setting = true; Fader.Value = volume; _setting = false;
        _muted = muted;
        ValueText.Text = L.Pct(Fader.Value);
        ValueText.Foreground = muted ? Draw.Dim : Draw.Fg;
        MuteToggle.Look(muted ? "Muted" : "Btn");
        Level.Dimmed = muted;
    }

    public void Push(float peak) => Level.Push(peak);

    void Fader_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ValueText == null) return;
        ValueText.Text = L.Pct(Fader.Value);
        if (!_setting) VolumeChanged?.Invoke(Fader.Value);
    }

    void Mute_Click(object s, RoutedEventArgs e) => MuteChanged?.Invoke(!_muted);
}
