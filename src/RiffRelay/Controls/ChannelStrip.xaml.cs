using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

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
        set { TitleText.Text = value; AutomationProperties.SetName(Fader, value + " seviyesi"); AutomationProperties.SetName(MuteToggle, value + " kanalını sessize al"); }
    }
    public double Maximum { get => Fader.Maximum; set => Fader.Maximum = value; }

    /// <summary>Olay üretmeden gösterir (başka sayfadan değiştiğinde).</summary>
    public void Show(double volume, bool muted)
    {
        _setting = true; Fader.Value = volume; _setting = false;
        _muted = muted;
        ValueText.Text = $"%{Fader.Value:F0}";
        ValueText.Foreground = muted ? Draw.Dim : Draw.Fg;
        MuteToggle.Background = muted ? Draw.Amber : Draw.Raised;
        MuteToggle.Foreground = (Brush)FindResource(muted ? "Ink" : "Fg");
        Level.Dimmed = muted;
    }

    public void Push(float peak) => Level.Push(peak);

    void Fader_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ValueText == null) return;
        ValueText.Text = $"%{Fader.Value:F0}";
        if (!_setting) VolumeChanged?.Invoke(Fader.Value);
    }

    void Mute_Click(object s, RoutedEventArgs e) => MuteChanged?.Invoke(!_muted);
}
