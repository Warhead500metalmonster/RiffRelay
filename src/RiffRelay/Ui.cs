using System.Windows;

namespace RiffRelay;

/// <summary>Düğmenin Tag'indeki simgeyi yazının soluna koyar: g:Ui.Icon="True".</summary>
public static class Ui
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    public static bool GetIcon(DependencyObject o) => (bool)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, bool v) => o.SetValue(IconProperty, v);
}
