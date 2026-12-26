using Velopack;
using Velopack.Sources;

namespace RiffRelay;

/// <summary>GitHub sürümlerinden arka planda günceller. Çalarken asla kendiliğinden yeniden başlatmaz.</summary>
public sealed class Updater
{
    public const string RepoUrl = "https://github.com/Warhead500metalmonster/RiffRelay";
    readonly UpdateManager _mgr = new(new GithubSource(RepoUrl, null, false));
    bool _busy;

    public bool Installed => _mgr.IsInstalled;
    public string? ReadyVersion => _mgr.UpdatePendingRestart?.Version.ToString();
    public string Status { get; private set; } = "";
    public event Action? Changed;

    void Say(string s) { Status = s; Changed?.Invoke(); }

    /// <summary>Arayüz iş parçacığından çağrılır.</summary>
    public async Task Check()
    {
        if (_busy) return;
        if (!Installed) { Say("Bu kopya kurulu değil; güncelleme yalnızca kurulu sürümde çalışır."); return; }
        if (ReadyVersion != null) { Say($"{ReadyVersion} sürümü hazır."); return; }
        _busy = true;
        try
        {
            Say("Güncelleme denetleniyor…");
            var info = await Task.Run(_mgr.CheckForUpdatesAsync);
            if (info == null) { Say($"En güncel sürümü kullanıyorsun. Son denetim: {DateTime.Now:HH:mm}"); return; }
            Say($"{info.TargetFullRelease.Version} sürümü indiriliyor…");
            await Task.Run(() => _mgr.DownloadUpdatesAsync(info));
            Log.Write($"Güncelleme indirildi: {info.TargetFullRelease.Version}");
            Say($"{info.TargetFullRelease.Version} sürümü hazır.");
        }
        catch (Exception e)
        {
            Log.Write("Güncelleme denetlenemedi: " + e.Message);
            Say("Güncelleme denetlenemedi. İnternet bağlantını kontrol et.");
        }
        finally { _busy = false; }
    }

    public void ApplyAndRestart(bool resume)
    {
        if (_mgr.UpdatePendingRestart is { } v) _mgr.ApplyUpdatesAndRestart(v, resume ? ["--resume"] : []);
    }

    /// <summary>Uygulama kapanırken: hazır güncelleme varsa sessizce kurulsun, uygulama geri açılmasın.</summary>
    public void ApplyOnExit()
    {
        try { if (_mgr.IsInstalled && _mgr.UpdatePendingRestart is { } v) _mgr.WaitExitThenApplyUpdates(v, true, false); }
        catch (Exception e) { Log.Write("Güncelleme kurulamadı: " + e.Message); }
    }
}
