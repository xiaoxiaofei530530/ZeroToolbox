using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.Tests;

internal static partial class Program
{
    private static void TestSingleFileBootstrap()
    {
        var root = Path.Combine(WorkRoot, "single-bootstrap-main");
        var seeds = Path.Combine(WorkRoot, "single-bootstrap-seeds");
        Directory.CreateDirectory(seeds);
        var raw = Path.Combine(seeds, "download.exe");
        var rawNew = Path.Combine(seeds, "new.exe");
        var oldBytes = Enumerable.Repeat((byte)0x5A, 300_001).ToArray();
        var newBytes = Enumerable.Repeat((byte)0xA5, 310_007).ToArray();
        File.WriteAllBytes(raw, oldBytes);
        File.WriteAllBytes(rawNew, newBytes);
        var layout = new InstallLayout(root);
        var now = new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.Zero);

        var first = SingleFileBootstrap.PrepareLaunch(layout, raw, "1.4.0", now);
        var installed = layout.AppExe("1.4.0");
        Check(first.Action == SingleFileLaunchAction.Relaunch && first.ActiveVersion == "1.4.0" &&
              first.InstalledCopyCreated && PathEquals(first.ExecutablePath, installed) && File.Exists(installed),
            "single-file first launch adopts running exe and routes to managed copy");
        Check(File.ReadAllBytes(installed).AsSpan().SequenceEqual(oldBytes) &&
              Directory.GetFiles(layout.VersionDir("1.4.0"), "*.tmp").Length == 0 && Directory.GetFiles(layout.VersionsDir, "*.tmp", SearchOption.AllDirectories).Length == 0,
            "single-file adopted copy is byte-exact and leaves no staging file");
        var pointer = layout.ReadCurrent();
        Check(pointer is not null && pointer.Version == "1.4.0" && pointer.Previous == string.Empty &&
              pointer.Path == Path.Combine("versions", "1.4.0") && layout.ReadPending() is null &&
              layout.ReadHealthyVersion() == "1.4.0",
            "single-file adoption writes current, healthy and no update transaction");
        Check(File.ReadAllText(Path.Combine(layout.LogsDir, "install.log")).Contains("single_file_adopted version=1.4.0"), "single-file adoption is logged without credential material");

        var again = SingleFileBootstrap.PrepareLaunch(layout, installed, "1.4.0", now.AddMinutes(1));
        Check(again.Action == SingleFileLaunchAction.Continue && again.ActiveVersion == "1.4.0" &&
              !again.InstalledCopyCreated && !again.RecoveredPendingUpdate && File.ReadAllBytes(installed).AsSpan().SequenceEqual(oldBytes),
            "single-file repeated launch continues in place without copying again");

        var newer = SingleFileBootstrap.PrepareLaunch(layout, rawNew, "1.5.0", now.AddMinutes(2));
        var targetNew = layout.AppExe("1.5.0");
        Check(newer.Action == SingleFileLaunchAction.Relaunch && newer.ActiveVersion == "1.5.0" && newer.InstalledCopyCreated &&
              File.ReadAllBytes(targetNew).AsSpan().SequenceEqual(newBytes) && File.ReadAllBytes(installed).AsSpan().SequenceEqual(oldBytes),
            "running a newer standalone exe installs it without deleting the previous version");
        pointer = layout.ReadCurrent();
        Check(pointer is not null && pointer.Version == "1.5.0" && pointer.Previous == "1.4.0", "single-file newer standalone exe records previous version");

        var staleInstalled = SingleFileBootstrap.PrepareLaunch(layout, installed, "1.4.0", now.AddMinutes(3));
        Check(staleInstalled.Action == SingleFileLaunchAction.Relaunch && staleInstalled.ActiveVersion == "1.5.0" &&
              PathEquals(staleInstalled.ExecutablePath, targetNew) && !staleInstalled.InstalledCopyCreated,
            "older installed exe routes to current signed-update winner");
        var rawOld = Path.Combine(seeds, "older-download.exe");
        File.WriteAllBytes(rawOld, oldBytes);
        var staleRaw = SingleFileBootstrap.PrepareLaunch(layout, rawOld, "1.3.0", now.AddMinutes(4));
        Check(staleRaw.Action == SingleFileLaunchAction.Relaunch && staleRaw.ActiveVersion == "1.5.0" &&
              !Directory.Exists(layout.VersionDir("1.3.0")) && layout.ReadCurrent()!.Version == "1.5.0",
            "older standalone exe routes to active version without downgrading");
        var rawSame = SingleFileBootstrap.PrepareLaunch(layout, rawNew, "1.5.0", now.AddMinutes(5));
        Check(rawSame.Action == SingleFileLaunchAction.Relaunch && rawSame.ActiveVersion == "1.5.0" &&
              PathEquals(rawSame.ExecutablePath, targetNew) && !rawSame.InstalledCopyCreated,
            "standalone duplicate of active version routes to installed copy without overwriting it");

        var repairRoot = Path.Combine(WorkRoot, "single-bootstrap-repair");
        var repairLayout = new InstallLayout(repairRoot);
        repairLayout.EnsureDirectories();
        var repairExe = repairLayout.AppExe("1.6.0");
        Directory.CreateDirectory(Path.GetDirectoryName(repairExe)!);
        File.WriteAllBytes(repairExe, oldBytes);
        var repaired = SingleFileBootstrap.PrepareLaunch(repairLayout, repairExe, "1.6.0", now);
        Check(repaired.Action == SingleFileLaunchAction.Continue && repairLayout.ReadCurrent()?.Version == "1.6.0" &&
              !repaired.InstalledCopyCreated, "installed single-file exe repairs missing ownership pointer");

        // Signed update installed its target, wrote pending, then switched current and the process was killed before commit.
        layout.WriteCurrent(new CurrentPointer("1.5.0", "1.4.0", Path.Combine("versions", "1.5.0")));
        layout.WritePending(new PendingTransaction("txn-test", "1.4.0", "1.5.0", string.Empty, now.ToString("O")));
        var recovered = SingleFileBootstrap.PrepareLaunch(layout, targetNew, "1.5.0", now.AddMinutes(6));
        Check(recovered.Action == SingleFileLaunchAction.Relaunch && recovered.ActiveVersion == "1.4.0" &&
              recovered.RecoveredPendingUpdate && PathEquals(recovered.ExecutablePath, installed) &&
              layout.ReadPending() is null && layout.ReadCurrent()!.Version == "1.4.0",
            "single-file launch recovers interrupted signed update and routes back to previous executable");

        // A second interrupted update rolled the pointer back but the new target was launched by hand.
        layout.WritePending(new PendingTransaction("txn-second", "1.4.0", "1.5.0", string.Empty, now.ToString("O")));
        layout.WriteCurrent(new CurrentPointer("1.4.0", string.Empty, Path.Combine("versions", "1.4.0")));
        var discarded = SingleFileBootstrap.PrepareLaunch(layout, targetNew, "1.5.0", now.AddMinutes(7));
        Check(discarded.Action == SingleFileLaunchAction.Relaunch && discarded.ActiveVersion == "1.4.0" &&
              !discarded.RecoveredPendingUpdate && layout.ReadPending() is null,
            "single-file launch discards stale pending marker and honors rolled-back pointer");

        var badRoot = Path.Combine(WorkRoot, "single-bootstrap-invalid");
        var badLayout = new InstallLayout(badRoot);
        Throws<SingleFileBootstrapException>(() => SingleFileBootstrap.PrepareLaunch(badLayout, raw, "../1.4.0", now), "single-file bootstrap rejects invalid self version");
        Throws<SingleFileBootstrapException>(() => SingleFileBootstrap.PrepareLaunch(badLayout, Path.Combine(seeds, "missing.exe"), "1.4.0", now), "single-file bootstrap wraps missing running executable as safe bootstrap error");
        Check(badLayout.ReadCurrent() is null && Directory.GetFiles(badLayout.VersionsDir, "*.tmp", SearchOption.AllDirectories).Length == 0, "failed adoption leaves no pointer or staging debris");
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static string? ReadHealthyVersion(this InstallLayout layout)
    {
        if (!File.Exists(layout.HealthyPath)) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(layout.HealthyPath));
        return document.RootElement.GetProperty("version").GetString();
    }
}
