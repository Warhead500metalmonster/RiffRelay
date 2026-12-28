using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace RiffRelay.Tests;

/// <summary>Çevrilmemiş metin kalmasın: kaynak kodu tarar.</summary>
public class LanguageTests
{
    static string Src([CallerFilePath] string me = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, "..", "..", "src", "RiffRelay"));
    static IEnumerable<string> Files(string ext) => Directory.GetFiles(Src(), ext, SearchOption.AllDirectories)
        .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !Path.GetFileName(f).StartsWith("L."));
    static readonly Regex Turkish = new("[çğıöşüÇĞİÖŞÜ]");

    [Fact]
    public void Every_text_has_an_english_translation()
    {
        var keys = new HashSet<string>();
        foreach (var f in Files("*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), "L\\.[TF]\\(\"((?:[^\"\\\\]|\\\\.)*)\""))
                keys.Add(Regex.Unescape(m.Groups[1].Value));
        foreach (var f in Files("*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{g:T '((?:[^'\\]|\\.)*)'\}"))
                keys.Add(WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\\'", "'"));
        foreach (var g in Audio.Groove.All) if (g != null && Turkish.IsMatch(g.Name)) keys.Add(g.Name);
        foreach (var t in Tuning.All) if (Turkish.IsMatch(t.Name)) keys.Add(t.Name);
        Assert.True(keys.Count > 150);
        var missing = keys.Where(k => !L.Has(k)).ToList();
        Assert.True(missing.Count == 0, "Çevirisi yok:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void No_turkish_text_bypasses_translation()
    {
        var bad = new List<string>();
        foreach (var f in Files("*.xaml"))
            foreach (Match m in Regex.Matches(Regex.Replace(File.ReadAllText(f), "<!--.*?-->", "", RegexOptions.Singleline), "\\w=\"([^\"]*)\""))
                if (Turkish.IsMatch(m.Value) && !m.Value.Contains("{g:T") && m.Groups[1].Value != "Türkçe") bad.Add(Path.GetFileName(f) + ": " + m.Value);
        foreach (var f in Files("*.cs"))
            foreach (var line in File.ReadAllLines(f))
            {
                var code = Regex.Replace(line, @"(^|\s)//.*$", "");
                if (code.Contains("Log.Write(") || code.Contains("Name = \"") || code.Contains("new(\"")) continue;
                foreach (Match m in Regex.Matches(code, "(L\\.[TF]\\()?\\$?\"(?:[^\"\\\\]|\\\\.)*\""))
                    if (Turkish.IsMatch(m.Value) && !m.Value.StartsWith("L.")) bad.Add(Path.GetFileName(f) + ": " + m.Value);
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void English_texts_are_english_and_keep_placeholders()
    {
        try
        {
            L.Set("en");
            foreach (var f in Files("*.cs"))
                foreach (Match m in Regex.Matches(File.ReadAllText(f), "L\\.F\\(\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    var k = Regex.Unescape(m.Groups[1].Value); var en = L.T(k);
                    Assert.Equal(Regex.Matches(k, @"\{\d").Select(x => x.Value).Order(), Regex.Matches(en, @"\{\d").Select(x => x.Value).Order());
                    Assert.False(Turkish.IsMatch(en), en);
                }
            Assert.Equal("58%", L.Pct(58)); Assert.Equal("Start", L.T("Başlat"));
            L.Set("tr"); Assert.Equal("%58", L.Pct(58)); Assert.Equal("Başlat", L.T("Başlat"));
        }
        finally { L.Set("tr"); }
    }
}
