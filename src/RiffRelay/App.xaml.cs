using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace RiffRelay;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // İki kopya aynı anda çalışırsa ses çift gelir.
        _single = new Mutex(true, "RiffRelay.SingleInstance" + Program.Profile, out bool first);
        if (!first)
        {
            foreach (var p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                if (p.Id != Environment.ProcessId && p.MainWindowHandle != 0)
                {
                    ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                }
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, a) =>
        {
            Log.Write("HATA " + a.Exception);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Write("ÇÖKME " + a.ExceptionObject);
        DisablePowerThrottling();
        // Bellek temizliğini arayüz iş parçacığı yapar ve o sırada ses bekler; başka programlar araya girip bunu uzatmasın.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; } catch { }
        Audio.WavRecorder.Prepare();
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        L.Set(Settings.Load().Language);
        var w = new MainWindow();
        if (Program.Offscreen) { w.ShowActivated = w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = w.Top = -20000; }
        w.Show();
    }

    // Pencere arkadayken Windows 11 işlemciyi kısmasın; yoksa ses takılabilir.
    static void DisablePowerThrottling()
    {
        var s = new PowerThrottling { Version = 1, ControlMask = 1 | 4, StateMask = 0 };
        SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref s, Marshal.SizeOf<PowerThrottling>());
    }

    struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PowerThrottling s, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
}
