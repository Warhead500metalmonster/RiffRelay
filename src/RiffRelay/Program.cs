using Velopack;

namespace RiffRelay;

/// <summary>Komut satırı: --profile AD (ayrı ayarlarla çalışır), --demo (yapay gitar sesi), --offscreen (pencere ekran dışında; denemeler kullanıcıyı bölmesin), --resume (güncellemeden sonra çalmaya devam).</summary>
public static class Program
{
    public static string? Profile { get; private set; }
    public static bool Demo { get; private set; }
    public static bool Offscreen { get; private set; }
    public static bool Resume { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Kurulum/güncelleme sırasında Velopack uygulamayı kısa süreliğine çağırır; pencere açılmadan önce olmalı.
        VelopackApp.Build().Run();
        int p = Array.IndexOf(args, "--profile");
        if (p >= 0 && p + 1 < args.Length) Profile = string.Concat(args[p + 1].Where(char.IsLetterOrDigit));
        Demo = args.Contains("--demo");
        Offscreen = args.Contains("--offscreen");
        Resume = args.Contains("--resume");
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
