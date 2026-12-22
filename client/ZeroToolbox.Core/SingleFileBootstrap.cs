using System.Security.Cryptography;
using System.Text;

namespace ZeroToolbox.Core;

public enum SingleFileLaunchAction
{
    Continue,
    Relaunch,
}

public sealed record SingleFileLaunchDecision(
    SingleFileLaunchAction Action,
    string ExecutablePath,
    string ActiveVersion,
    bool InstalledCopyCreated,
    bool RecoveredPendingUpdate);

public sealed class SingleFileBootstrapException : IOException
{
    public SingleFileBootstrapException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Adopts a running single-file executable into the normal versioned install layout.
/// Signed updates remain owned by <see cref="UpdateInstaller"/>; every launch is
/// routed through its current.json pointer, including recovery after interruption.
/// </summary>
public static class SingleFileBootstrap
{
    private const int CopyBufferSize = 1024 * 1024;

    public static SingleFileLaunchDecision PrepareLaunch(
        InstallLayout layout, string runningExecutable, string version, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!SemVer.TryParse(version, out var selfVersion))
            throw new SingleFileBootstrapException("当前程序版本信息无效，无法初始化运行环境。");
        if (string.IsNullOrWhiteSpace(runningExecutable))
            throw new SingleFileBootstrapException("无法确定当前程序文件的位置，请重新打开 ZeroToolbox。");

        var rootKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(layout.Root.ToUpperInvariant())));
        using var gate = new Mutex(false, "Local\\ZeroToolbox.SingleFileBootstrap." + rootKey[..32]);
        var owned = false;
        try
        {
            try { owned = gate.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned)
                throw new SingleFileBootstrapException("ZeroToolbox 正在完成启动准备，请稍后重试。");
            try
            {
                return PrepareUnderLock(layout, Path.GetFullPath(runningExecutable), selfVersion, now);
            }
            catch (SingleFileBootstrapException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SingleFileBootstrapException(
                    "无法准备 ZeroToolbox 的本机运行环境。请检查应用数据目录的可用空间和写入权限后重试。", ex);
            }
        }
        finally
        {
            if (owned) gate.ReleaseMutex();
        }
    }

    private static SingleFileLaunchDecision PrepareUnderLock(
        InstallLayout layout, string running, SemVer selfVersion, DateTimeOffset now)
    {
        layout.EnsureDirectories();
        var recovered = RecoveryService.RecoverPending(layout);
        var current = layout.ReadCurrent();
        var version = selfVersion.Text;
        var target = Path.GetFullPath(layout.AppExe(version));

        if (PathEquals(running, target))
        {
            if (current is not null && SemVer.TryParse(current.Version, out var selected))
            {
                if (selected.Text == version)
                    return new SingleFileLaunchDecision(SingleFileLaunchAction.Continue, target, version, false, recovered);

                var selectedExe = Path.GetFullPath(layout.AppExe(selected.Text));
                if (File.Exists(selectedExe))
                    return new SingleFileLaunchDecision(SingleFileLaunchAction.Relaunch, selectedExe, selected.Text, false, recovered);
            }

            // An orphaned installed copy is still a valid runnable fallback when the pointer is missing or broken.
            WriteOwnership(layout, selfVersion, string.Empty, now, "single_file_pointer_repaired");
            return new SingleFileLaunchDecision(SingleFileLaunchAction.Continue, target, version, false, recovered);
        }

        if (current is not null && SemVer.TryParse(current.Version, out var activeVersion))
        {
            var activeExe = Path.GetFullPath(layout.AppExe(activeVersion.Text));
            if (File.Exists(activeExe))
            {
                if (selfVersion.CompareTo(activeVersion) > 0)
                {
                    InstallRunningCopy(layout, running, selfVersion, activeVersion.Text, now);
                    return new SingleFileLaunchDecision(SingleFileLaunchAction.Relaunch, target, version, true, recovered);
                }
                return new SingleFileLaunchDecision(SingleFileLaunchAction.Relaunch, activeExe, activeVersion.Text, false, recovered);
            }
        }

        // First launch, or recovery when no recorded active executable exists.
        InstallRunningCopy(layout, running, selfVersion, string.Empty, now);
        return new SingleFileLaunchDecision(SingleFileLaunchAction.Relaunch, target, version, true, recovered);
    }

    private static void InstallRunningCopy(
        InstallLayout layout, string running, SemVer version, string previous, DateTimeOffset now)
    {
        var target = layout.AppExe(version.Text);
        Directory.CreateDirectory(layout.VersionDir(version.Text));
        var temporary = target + ".bootstrap-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var source = new FileStream(running, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan))
            using (var destination = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.SequentialScan))
            {
                source.CopyTo(destination, CopyBufferSize);
                destination.Flush(true);
                if (destination.Length != source.Length)
                    throw new IOException("The adopted executable length did not match its source.");
            }
            File.Move(temporary, target, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
        WriteOwnership(layout, version, previous, now, "single_file_adopted");
    }

    private static void WriteOwnership(
        InstallLayout layout, SemVer version, string previous, DateTimeOffset now, string logEvent)
    {
        layout.WriteCurrent(new CurrentPointer(version.Text, previous, Path.Combine("versions", version.Text)));
        layout.WriteHealthy(new HealthyPointer(version.Text, now.ToUniversalTime().ToString("O")));
        InstallLog.Write(layout, logEvent + " version=" + version.Text + " previous=" + (previous.Length == 0 ? "none" : previous));
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
}
