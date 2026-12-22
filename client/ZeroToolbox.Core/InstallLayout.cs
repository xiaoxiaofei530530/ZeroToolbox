using System.Text.Json;

namespace ZeroToolbox.Core;

public sealed record CurrentPointer(string Version, string Previous, string Path);
public sealed record PendingTransaction(
    string TransactionId, string FromVersion, string ToVersion, string FromPrevious, string CreatedAt);
public sealed record HealthyPointer(string Version, string VerifiedAt);
public sealed record InstallResult(
    string Version, string PreviousVersion, bool RestartRequired, string Message);

public sealed class InstallLayout
{
    public string Root { get; }
    public string ChannelDir { get; }
    public string VersionsDir { get; }
    public string UpdatesDir { get; }
    public string LogsDir { get; }
    public string CurrentPath { get; }
    public string PendingPath { get; }
    public string HealthyPath { get; }

    public InstallLayout(string root)
    {
        Root = Path.GetFullPath(root);
        ChannelDir = Path.Combine(Root, "channels", "win-x64");
        VersionsDir = Path.Combine(ChannelDir, "versions");
        UpdatesDir = Path.Combine(Root, "updates");
        LogsDir = Path.Combine(Root, "logs");
        CurrentPath = Path.Combine(ChannelDir, "current.json");
        PendingPath = Path.Combine(ChannelDir, "pending.json");
        HealthyPath = Path.Combine(ChannelDir, "healthy.json");
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(VersionsDir);
        Directory.CreateDirectory(UpdatesDir);
        Directory.CreateDirectory(LogsDir);
    }

    public string VersionDir(string version) => Path.Combine(VersionsDir, SemVer.Parse(version).Text);
    public string AppExe(string version) => Path.Combine(VersionDir(version), "ZeroToolbox.exe");

    public CurrentPointer? ReadCurrent() => ReadJson<CurrentPointer>(CurrentPath);
    public PendingTransaction? ReadPending() => ReadJson<PendingTransaction>(PendingPath);
    public void WriteCurrent(CurrentPointer pointer) => AtomicFiles.WriteJson(CurrentPath, pointer, WireJson.Indented);
    public void WritePending(PendingTransaction pending) => AtomicFiles.WriteJson(PendingPath, pending, WireJson.Indented);
    public void WriteHealthy(HealthyPointer healthy) => AtomicFiles.WriteJson(HealthyPath, healthy, WireJson.Indented);

    private static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), WireJson.Options); }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }
}

public static class InstallLog
{
    public static void Write(InstallLayout layout, string message)
    {
        try
        {
            Directory.CreateDirectory(layout.LogsDir);
            File.AppendAllText(Path.Combine(layout.LogsDir, "install.log"),
                $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch { /* logging must not break startup or rollback */ }
    }
}
