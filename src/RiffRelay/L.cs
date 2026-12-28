using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;

namespace RiffRelay;

/// <summary>
/// Dil desteği. Kaynak metinler Türkçedir; İngilizceleri L.En.cs içindedir.
/// Kodda L.T("…") / L.F("… {0}", x), XAML'de {g:T '…'} kullanılır.
/// </summary>
public static partial class L
{
    public sealed class Source : INotifyPropertyChanged
    {
        public int Version { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Bump() { Version++; PropertyChanged?.Invoke(this, new(nameof(Version))); }
    }

    public static readonly Source Live = new();
    static readonly CultureInfo System = CultureInfo.CurrentUICulture;
    public static bool English { get; private set; }
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("tr-TR");
    public static event Action? Changed;

    /// <param name="lang">"tr", "en" ya da null (Windows'un dili; Türkçe değilse İngilizce).</param>
    public static void Set(string? lang)
    {
        English = (lang ?? System.TwoLetterISOLanguageName) != "tr";
        Culture = CultureInfo.GetCultureInfo(English ? "en-US" : "tr-TR");
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = Culture;
        Live.Bump();
        Changed?.Invoke();
    }

    public static string T(string tr) => English && En.TryGetValue(tr, out var en) ? en : tr;
    public static string F(string tr, params object?[] args) => string.Format(Culture, T(tr), args);
    /// <summary>Türkçede %58, İngilizcede 58%.</summary>
    public static string Pct(double v) => English ? $"{v:F0}%" : $"%{v:F0}";
    public static bool Has(string tr) => En.ContainsKey(tr);
}

/// <summary>XAML'de çevrilen metin; dil değişince kendiliğinden yenilenir.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")] public string Key { get; set; } = key;

    sealed class Conv : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) => L.T((string)p);
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
    static readonly Conv Converter = new();

    public override object ProvideValue(IServiceProvider sp) =>
        new Binding(nameof(L.Source.Version)) { Source = L.Live, Mode = BindingMode.OneWay, Converter = Converter, ConverterParameter = Key }.ProvideValue(sp);
}
