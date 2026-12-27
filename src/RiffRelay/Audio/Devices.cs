using NAudio.CoreAudioApi;

namespace RiffRelay.Audio;

public sealed record DeviceInfo(string Id, string Name)
{
    public bool IsPocketMaster => Name.Contains("Pocket Master", StringComparison.OrdinalIgnoreCase)
                               || Name.Contains("Sonicake", StringComparison.OrdinalIgnoreCase);
    /// <summary>"Hat (Pocket Master Audio)" → "Pocket Master Audio": asıl ad parantezin içindedir.</summary>
    public string DeviceName
    {
        get
        {
            int a = Name.IndexOf(" (", StringComparison.Ordinal);
            return a > 0 && Name.EndsWith(')') ? System.Text.RegularExpressions.Regex.Replace(Name[(a + 2)..^1], @"^\d+- ", "") : Name;
        }
    }
    public string ShortName => DeviceName == Name ? Name : $"{DeviceName} ({Name[..Name.IndexOf(" (", StringComparison.Ordinal)]})";
    public override string ToString() => Name;
}

public sealed record DeviceSnapshot(IReadOnlyList<DeviceInfo> Inputs, IReadOnlyList<DeviceInfo> Outputs, string? DefaultOutputId);

public static class Devices
{
    // Ses > Kayıt > Özellikler > Dinle sekmesindeki "Bu aygıtı dinle" kutusu.
    static readonly PropertyKey ListenKey = new(new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4"), 1);

    public static DeviceSnapshot Snapshot()
    {
        using var en = new MMDeviceEnumerator();
        string? def = null;
        if (en.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var d) && d != null)
            using (d) def = d.ID;
        return new(List(en, DataFlow.Capture), List(en, DataFlow.Render), def);
    }

    static List<DeviceInfo> List(MMDeviceEnumerator en, DataFlow flow)
    {
        var list = new List<DeviceInfo>();
        using var all = en.EnumerateAudioEndPoints(flow, DeviceState.Active);
        foreach (var dev in all)
            using (dev)
                try { list.Add(new(dev.ID, dev.FriendlyName)); } catch { /* listelenirken çıkarıldı */ }
        return list;
    }

    /// <summary>true/false: Windows'taki değer; null: okunamadı veya hiç ayarlanmamış.</summary>
    public static bool? IsListenEnabled(string inputId)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDevice(inputId);
            return dev.Properties.TryGetValue<bool>(ListenKey, out var v) ? v : null;
        }
        catch { return null; }
    }
}
