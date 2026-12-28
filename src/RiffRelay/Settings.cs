using System.IO;
using System.Text.Json;
using RiffRelay.Audio;

namespace RiffRelay;

public sealed class Settings
{
    /// <summary>null = otomatik (Pocket Master / Sonicake).</summary>
    public string? InputId { get; set; }
    public string? InputName { get; set; }
    /// <summary>Pocket Master takılıyken bilerek başka giriş seçildi; açılışta geri değiştirme.</summary>
    public bool InputOverPocket { get; set; }
    /// <summary>null = Windows'un varsayılan çıkışı.</summary>
    public string? OutputId { get; set; }
    public string? OutputName { get; set; }
    public double Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public bool GuitarMuted { get; set; }
    public bool TrackMuted { get; set; }
    public bool MetroMuted { get; set; }
    public LatencyMode Mode { get; set; } = LatencyMode.Dusuk;
    public bool AutoStart { get; set; }
    public bool TopMost { get; set; }
    public bool TunerMute { get; set; } = true;
    public int Tuning { get; set; }
    public double LoopVolume { get; set; } = 100;
    public bool LoopMuted { get; set; }
    /// <summary>Kayda yalnızca gitar değil, çalan her şey girsin.</summary>
    public bool RecordAll { get; set; }
    /// <summary>"tr", "en" ya da null (Windows'un dili).</summary>
    public string? Language { get; set; }
    public int Groove { get; set; }
    public bool LoopSync { get; set; } = true;
    public bool SpeedTrainer { get; set; }
    public double A4 { get; set; } = 440;
    public double Bpm { get; set; } = 100;
    public int Beats { get; set; } = 4;
    public double MetroVolume { get; set; } = 60;
    public string? LastTrack { get; set; }
    public double TrackVolume { get; set; } = 70;
    public bool TrackLoop { get; set; }
    public bool GlobalMuteKey { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public double? Width { get; set; }
    public double? Height { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }

    // Güncellemeler program klasörünü değiştirir; ayarlar ayrı yerde durmalı.
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiffRelay" + (Program.Profile is { } p ? "-" + p : ""));
    static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, FilePath, true);
        }
        catch { /* ayar yazılamazsa ses yine çalışsın */ }
    }
}
