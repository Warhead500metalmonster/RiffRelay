using System.IO;

namespace RiffRelay;

/// <summary>Sorun çıkarsa bakılacak küçük günlük (%APPDATA%\RiffRelay\log.txt).</summary>
static class Log
{
    static readonly object Lock = new();
    static string FilePath => Path.Combine(Settings.Folder, "log.txt");

    public static void Write(string text)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(Settings.Folder);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 512 * 1024) File.Delete(FilePath);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
            }
        }
        catch { }
    }
}
