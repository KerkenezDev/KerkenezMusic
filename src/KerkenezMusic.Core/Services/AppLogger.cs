using System.Collections.Concurrent;

namespace KerkenezMusic.Core.Services;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Source, string Message)
{
    public string FormattedLine => $"[{Timestamp:HH:mm:ss}] [{Level.ToString().ToUpperInvariant()}] [{Source}] {Message}";
}

public static class AppLogger
{
    private const int MaxRingEntries = 500;
    private static readonly ConcurrentQueue<LogEntry> Ring = new();
    private static readonly object FileLock = new();
    private static string? _logsFolder;

    public static event Action<LogEntry>? LogAdded;

    public static void Configure(string logsFolder)
    {
        _logsFolder = logsFolder;
        try { Directory.CreateDirectory(logsFolder); } catch { }
    }

    public static void Debug(string source, string message) => Write(LogLevel.Debug, source, message);
    public static void Info(string source, string message) => Write(LogLevel.Info, source, message);
    public static void Warn(string source, string message) => Write(LogLevel.Warn, source, message);
    public static void Error(string source, string message) => Write(LogLevel.Error, source, message);

    public static IReadOnlyList<LogEntry> GetRecentEntries() => Ring.ToArray();

    private static void Write(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, source, SanitizeMessage(message));
        Ring.Enqueue(entry);
        while (Ring.Count > MaxRingEntries && Ring.TryDequeue(out _)) { }

        LogAdded?.Invoke(entry);

        string? folder = _logsFolder;
        if (!string.IsNullOrWhiteSpace(folder))
        {
            lock (FileLock)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string logPath = Path.Combine(folder, $"kerkenez-music-{DateTime.Now:yyyy-MM-dd}.log");
                    File.AppendAllText(logPath, entry.FormattedLine + Environment.NewLine);
                }
                catch
                {
                    // Never throw from logger
                }
            }
        }
    }

    private static string SanitizeMessage(string msg)
    {
        if (string.IsNullOrEmpty(msg)) return "";
        // Guard against accidental token/cookie leakage in error strings
        if (msg.Contains("SAPISID", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Authorization:", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Cookie:", StringComparison.OrdinalIgnoreCase))
        {
            return "[REDACTED SENSITIVE AUTH DETAIL]";
        }
        return msg;
    }
}
