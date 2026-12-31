using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RiffRelay;

/// <summary>Düğmenin Tag'indeki simgeyi yazının soluna koyar: g:Ui.Icon="True".</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    /// <summary>**kalın** yazıyı biçimler.</summary>
    public static readonly DependencyProperty RichProperty = DependencyProperty.RegisterAttached("Rich", typeof(string), typeof(Ui), new PropertyMetadata(null, (o, e) =>
    {
        var t = (TextBlock)o; t.Inlines.Clear();
        var s = (string?)e.NewValue ?? "";
        var parts = s.Split("**");
        for (int i = 0; i < parts.Length; i++) t.Inlines.Add(new Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.SemiBold : t.FontWeight });
    }));
    public static string? GetRich(DependencyObject o) => (string?)o.GetValue(RichProperty);
    public static void SetRich(DependencyObject o, string? v) => o.SetValue(RichProperty, v);

    /// <summary>Simgenin rengi; verilmezse yazıyla aynı.</summary>
    public static readonly DependencyProperty IconBrushProperty = DependencyProperty.RegisterAttached("IconBrush", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetIconBrush(DependencyObject o) => (Brush?)o.GetValue(IconBrushProperty);
    public static void SetIconBrush(DependencyObject o, Brush? v) => o.SetValue(IconBrushProperty, v);

    /// <summary>Sayfa düğmesinde "şu anda çalıyor" noktası.</summary>
    public static readonly DependencyProperty LiveProperty = DependencyProperty.RegisterAttached("Live", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    public static bool GetLive(DependencyObject o) => (bool)o.GetValue(LiveProperty);
    public static void SetLive(DependencyObject o, bool v) => o.SetValue(LiveProperty, v);

    /// <summary>Düğmenin görünüşünü değiştirir (Btn, Big, Primary, Danger, Muted…).</summary>
    public static void Look(this Button b, string style) { var s = (Style)b.FindResource(style); if (b.Style != s) b.Style = s; }

    /// <summary>Boş yazı yer kaplamasın.</summary>
    public static void Say(this TextBlock t, string? s) { t.Text = s ?? ""; t.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible; }

    public static bool GetIcon(DependencyObject o) => (bool)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, bool v) => o.SetValue(IconProperty, v);
}
