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
        if (!Installed) { Say(L.T("Bu kopya kurulu değil; güncelleme yalnızca kurulu sürümde çalışır.")); return; }
        if (ReadyVersion != null) { Say(L.F("{0} sürümü hazır.", ReadyVersion)); return; }
        _busy = true;
        try
        {
            Say(L.T("Güncelleme denetleniyor…"));
            var info = await Task.Run(_mgr.CheckForUpdatesAsync);
            if (info == null) { Say(L.F("En güncel sürümü kullanıyorsun. Son denetim: {0:HH:mm}", DateTime.Now)); return; }
            Say(L.F("{0} sürümü indiriliyor…", info.TargetFullRelease.Version));
            await Task.Run(() => _mgr.DownloadUpdatesAsync(info));
            Log.Write($"Güncelleme indirildi: {info.TargetFullRelease.Version}");
            Say(L.F("{0} sürümü hazır.", info.TargetFullRelease.Version));
        }
        catch (Exception e)
        {
            Log.Write("Güncelleme denetlenemedi: " + e.Message);
            Say(L.T("Güncelleme denetlenemedi. İnternet bağlantını kontrol et."));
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
