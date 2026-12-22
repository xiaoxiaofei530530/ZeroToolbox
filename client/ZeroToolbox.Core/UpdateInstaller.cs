using System.Diagnostics;
using System.IO.Compression;

namespace ZeroToolbox.Core;

public static class UpdateInstaller
{
    private const string AppFileName = "ZeroToolbox.exe";

    public static async Task<VerifiedUpdate?> CheckAsync(
        ApiClient api, string token, string installId, string currentVersion, string pinnedPublicKeySpkiBase64, CancellationToken ct = default)
    {
        var response = await api.CheckUpdatesAsync(token, installId, currentVersion, UpdateSignature.Platform, ct);
        return UpdateSignature.Verify(response, currentVersion, pinnedPublicKeySpkiBase64);
    }

    /// <summary>Download to a new transaction folder, verify size/hash, then return the archive path.</summary>
    public static async Task<string> DownloadAsync(
        InstallLayout layout, VerifiedUpdate update, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        layout.EnsureDirectories();
        var txn = NewTransactionId();
        var dir = Path.Combine(layout.UpdatesDir, txn);
        Directory.CreateDirectory(dir);
        var archive = Path.Combine(dir, "update.zip");
        await UpdateDownloader.DownloadAsync(update.Manifest.Url, update.Manifest.Size,
            update.Manifest.Sha256, archive, progress, ct);
        return archive;
    }

    public static async Task<InstallResult> ApplyAsync(
        InstallLayout layout, VerifiedUpdate update, string verifiedArchivePath, CancellationToken ct = default)
    {
        layout.EnsureDirectories();
        var current = layout.ReadCurrent()
            ?? throw new UpdateInstallException("找不到当前版本指针，拒绝安装更新。", false);
        var target = SemVer.Parse(update.Manifest.Version);
        if (!SemVer.TryParse(current.Version, out var active) || target.CompareTo(active) <= 0)
            throw new UpdateInstallException("目标版本必须高于当前版本。", false);
        if (layout.ReadPending() is not null)
            throw new UpdateInstallException("检测到未完成的更新事务，请先重新启动客户端完成恢复。", false);

        var txn = NewTransactionId();
        var staging = Path.Combine(layout.UpdatesDir, "staging", txn);
        var targetDir = layout.VersionDir(target.Text);
        Directory.CreateDirectory(staging);
        try
        {
            ExtractArchiveSafely(verifiedArchivePath, staging);
            if (!File.Exists(Path.Combine(staging, AppFileName)))
                throw new UpdateInstallException("更新包缺少 " + AppFileName + "。", false);
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
            Directory.Move(staging, targetDir);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or UpdateInstallException)
        {
            TryDelete(staging);
            if (ex is UpdateInstallException u) throw;
            throw new UpdateInstallException("解压或准备更新失败，当前版本未改变：" + ex.Message, true, ex);
        }

        // The candidate is an isolated process. A failed self-test never switches current.json.
        var health = await RunSelfTestAsync(targetDir, layout.Root, target.Text, ct);
        if (!health.Ok)
        {
            TryDelete(targetDir);
            InstallLog.Write(layout, $"update_install_rolled_back txn={txn} from={current.Version} to={target} stage=self_test reason={health.Summary}");
            throw new UpdateInstallException($"新版本 {target} 自检失败，已回滚到 {current.Version}：{health.Summary}", true);
        }

        var pending = new PendingTransaction(txn, current.Version, target.Text, current.Previous, DateTimeOffset.UtcNow.ToString("O"));
        try
        {
            layout.WritePending(pending);
            layout.WriteCurrent(new CurrentPointer(target.Text, current.Version, Path.Combine("versions", target.Text)));
            layout.WriteHealthy(new HealthyPointer(target.Text, DateTimeOffset.UtcNow.ToString("O")));
            File.Delete(layout.PendingPath);
            TryDelete(Path.Combine(layout.UpdatesDir, "staging"));
            InstallLog.Write(layout, $"update_install_committed txn={txn} from={current.Version} to={target}");
            return new InstallResult(target.Text, current.Version, true,
                $"已验证并安装 {target}。重启客户端后生效；启动器会在异常退出时回滚到 {current.Version}。");
        }
        catch (Exception ex)
        {
            var rolledBack = RecoveryService.TryRollbackPending(layout, "commit_error");
            throw new UpdateInstallException(rolledBack
                ? $"切换版本失败，已回滚到 {current.Version}。"
                : "切换版本失败；下次启动将依据 pending.json 自动回滚。", rolledBack, ex);
        }
    }

    private static void ExtractArchiveSafely(string archivePath, string staging)
    {
        var root = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(archivePath);
        long total = 0;
        if (zip.Entries.Count > 10_000) throw new InvalidDataException("更新包文件数量过多。");
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (entry.FullName.Replace('\\', '/').Split('/').Any(part => part == "..") ||
                Path.IsPathRooted(entry.FullName) || entry.FullName.Contains(':'))
                throw new InvalidDataException("更新包包含非法路径。");
            total += entry.Length;
            if (total > 512L * 1024 * 1024) throw new InvalidDataException("更新包解压大小超限。");
            var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包路径越界。");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }

    private static async Task<(bool Ok, string Summary)> RunSelfTestAsync(
        string versionDir, string dataRoot, string expectedVersion, CancellationToken ct)
    {
        var exe = Path.Combine(versionDir, AppFileName);
        var psi = new ProcessStartInfo
        {
            FileName = exe, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = versionDir,
        };
        psi.ArgumentList.Add("--self-test");
        psi.ArgumentList.Add("--data-dir"); psi.ArgumentList.Add(dataRoot);
        psi.ArgumentList.Add("--expected-version"); psi.ArgumentList.Add(expectedVersion);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using var proc = Process.Start(psi) ?? throw new UpdateInstallException("无法启动候选版本自检。", false);
            var stdout = proc.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = proc.StandardError.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            var summary = (await stdout).Trim();
            if (summary.Length > 500) summary = summary[..500];
            if (proc.ExitCode == 0 && summary.Contains("SELF_TEST_OK", StringComparison.Ordinal))
                return (true, "SELF_TEST_OK");
            var err = (await stderr).Trim();
            return (false, $"exit={proc.ExitCode} {summary} {err}".Trim());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { Process.GetProcessesByName("ZeroToolbox").Where(p => p.MainModule?.FileName?.StartsWith(versionDir, StringComparison.OrdinalIgnoreCase) == true).ToList().ForEach(p => p.Kill()); }
            catch { }
            return (false, "self-test timeout");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return (false, ex.Message);
        }
    }

    private static string NewTransactionId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..8];

    internal static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); else if (File.Exists(path)) File.Delete(path); }
        catch { }
    }
}
