using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RiffRelay;

/// <summary>Düğmenin Tag'indeki simgeyi yazının soluna koyar: g:Ui.Icon="True".</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    /// <summary>**kalın** yazıyı ve baştaki "1." numarasını biçimler.</summary>
    public static readonly DependencyProperty RichProperty = DependencyProperty.RegisterAttached("Rich", typeof(string), typeof(Ui), new PropertyMetadata(null, (o, e) =>
    {
        var t = (TextBlock)o; t.Inlines.Clear();
        var s = (string?)e.NewValue ?? "";
        if (s.Length > 2 && char.IsDigit(s[0]) && s[1] == '.')
        {
            t.Inlines.Add(new Run(s[..2] + " ") { FontWeight = FontWeights.Bold, Foreground = Draw.Amber });
            s = s[2..].TrimStart();
        }
        var parts = s.Split("**");
        for (int i = 0; i < parts.Length; i++) t.Inlines.Add(new Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.SemiBold : t.FontWeight });
    }));
    public static string? GetRich(DependencyObject o) => (string?)o.GetValue(RichProperty);
    public static void SetRich(DependencyObject o, string? v) => o.SetValue(RichProperty, v);

    public static bool GetIcon(DependencyObject o) => (bool)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, bool v) => o.SetValue(IconProperty, v);
}
