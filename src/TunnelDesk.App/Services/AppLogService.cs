using System.IO;
using TunnelDesk.Core.Logging;

namespace TunnelDesk.App.Services;

public sealed class AppLogService
{
    public static string DefaultLogDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TunnelDesk", "Logs");
    public string LogDirectory { get; }
    public string StartupLogPath => Path.Combine(LogDirectory, "startup.log");
    public string RuntimeLogPath => Path.Combine(LogDirectory, "runtime.log");

    private AppLogService(string logDirectory)
    {
        LogDirectory = logDirectory;
        Directory.CreateDirectory(LogDirectory);
    }

    public static AppLogService CreateDefault() => new(DefaultLogDirectory);

    public void Info(string message) => Append(RuntimeLogPath, $"{DateTimeOffset.Now:u} INFO {message}");

    public void Write(TunnelLogEntry entry) => Append(RuntimeLogPath, $"{entry.Timestamp:u} {entry.Severity} {entry.Message} {entry.Detail}".TrimEnd());

    public string WriteStartupFailure(Exception exception)
    {
        Append(StartupLogPath, $"{DateTimeOffset.Now:u} {exception}");
        return StartupLogPath;
    }

    private static void Append(string path, string line)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, line + Environment.NewLine);
    }
}
