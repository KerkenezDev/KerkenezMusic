using System.IO;

namespace KerkenezMusic.Core;

public sealed class AppPaths
{
    public static AppPaths Default { get; } = new AppPaths();

    public string SuiteFolder { get; }
    public string AppDataFolder { get; }
    public string PlaylistsFolder { get; }
    public string CacheFolder { get; }
    public string ThumbsCacheFolder { get; }
    public string LogsFolder { get; }
    public string NativeFolder { get; }
    public string TempFolder { get; }

    public string ConfigFilePath { get; }
    public string FoldersCsvPath { get; }
    public string QueueJsonPath { get; }
    public string MetadataDbPath { get; }
    public string ListeningDbPath { get; }

    public AppPaths(string? appDataOverride = null, string? tempOverride = null)
    {
        if (string.IsNullOrWhiteSpace(appDataOverride))
        {
            appDataOverride = Environment.GetEnvironmentVariable("KERKENEZ_MUSIC_APPDATA");
        }

        if (string.IsNullOrWhiteSpace(appDataOverride))
        {
            SuiteFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kerkenez");
            AppDataFolder = Path.Combine(SuiteFolder, "music");
        }
        else
        {
            AppDataFolder = appDataOverride;
            SuiteFolder = Path.GetDirectoryName(appDataOverride) ?? appDataOverride;
        }

        PlaylistsFolder = Path.Combine(AppDataFolder, "playlists");
        CacheFolder = Path.Combine(AppDataFolder, "cache");
        ThumbsCacheFolder = Path.Combine(CacheFolder, "thumbs");
        LogsFolder = Path.Combine(AppDataFolder, "logs");
        NativeFolder = Path.Combine(AppDataFolder, "native");

        TempFolder = string.IsNullOrWhiteSpace(tempOverride)
            ? Path.Combine(Path.GetTempPath(), "Kerkenez", "music")
            : tempOverride;

        ConfigFilePath = Path.Combine(AppDataFolder, "config.json");
        FoldersCsvPath = Path.Combine(AppDataFolder, "folders.csv");
        QueueJsonPath = Path.Combine(AppDataFolder, "queue.json");
        MetadataDbPath = Path.Combine(CacheFolder, "metadata.db");
        ListeningDbPath = Path.Combine(AppDataFolder, "listening.db");
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(SuiteFolder);
        Directory.CreateDirectory(AppDataFolder);
        Directory.CreateDirectory(PlaylistsFolder);
        Directory.CreateDirectory(CacheFolder);
        Directory.CreateDirectory(ThumbsCacheFolder);
        Directory.CreateDirectory(LogsFolder);
    }

    public void CleanTempFolder()
    {
        try
        {
            if (!Directory.Exists(TempFolder)) return;

            var dirInfo = new DirectoryInfo(TempFolder);
            foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    file.Attributes = FileAttributes.Normal;
                    file.Delete();
                }
                catch
                {
                    // Best effort cleanup for locked temp files
                }
            }

            foreach (var subDir in dirInfo.EnumerateDirectories("*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.FullName.Length))
            {
                try { subDir.Delete(false); } catch { }
            }

            try
            {
                if (!dirInfo.EnumerateFileSystemInfos().Any())
                {
                    Directory.Delete(TempFolder, false);
                }
            }
            catch { }
        }
        catch
        {
            // Ignore temp cleanup failures
        }
    }
}
