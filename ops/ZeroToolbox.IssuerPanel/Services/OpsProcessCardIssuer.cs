using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZeroToolbox.IssuerPanel.Services;

public sealed record OpsGenerationRequest(int Count, int? DurationDays, string AdminCredentialPath, string StagingFile)
{
    public bool IsPermanent => DurationDays is null;
}

public enum OpsFailureKind
{
    None,
    Unauthorized,
    Forbidden,
    RateLimited,
    ServerUnavailable,
    ConnectionFailed,
    TimedOut,
    LaunchFailed,
    InvalidResponse,
    ProcessFailed,
}

public sealed record OpsGenerationResult(
    bool Success,
    int Count,
    int? DurationDays,
    string? PlaintextFile,
    OpsFailureKind Failure);

public interface ICardIssuer
{
    Task<OpsGenerationResult> GenerateAsync(OpsGenerationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs the already-built Ops as a hidden child process. Only its path arguments are visible here;
/// the panel never reads the administrator credential file or displays Ops output.
/// </summary>
public sealed partial class OpsProcessCardIssuer : ICardIssuer
{
    private readonly string _hostExecutable;
    private readonly string _opsAssembly;
    private readonly TimeSpan _timeout;
    private readonly bool _passAssemblyArgument;

    public OpsProcessCardIssuer(string hostExecutable, string opsAssembly, TimeSpan? timeout = null, bool passAssemblyArgument = true)
    {
        _hostExecutable = hostExecutable;
        _opsAssembly = opsAssembly;
        _timeout = timeout ?? TimeSpan.FromSeconds(45);
        _passAssemblyArgument = passAssemblyArgument;
    }

    public static OpsProcessCardIssuer CreateDefault()
    {
        // A packaged copy carries a self-contained Ops executable and needs no machine-wide runtime.
        var packaged = OpsLocator.FindPackagedOpsExecutable();
        if (packaged is not null)
            return new OpsProcessCardIssuer(packaged, packaged, passAssemblyArgument: false);

        var opsAssembly = OpsLocator.FindOpsAssembly()
            ?? throw new OpsLaunchException("未找到现有 Ops 发卡组件，请先构建 Ops 或使用完整发布目录。");
        var host = OpsLocator.FindDotnetHost()
            ?? throw new OpsLaunchException("未找到可运行现有 Ops 的 .NET 运行时宿主。");
        return new OpsProcessCardIssuer(host, opsAssembly);
    }

    public async Task<OpsGenerationResult> GenerateAsync(OpsGenerationRequest request, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _hostExecutable,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(_opsAssembly) ?? AppContext.BaseDirectory,
        };
        if (_passAssemblyArgument) startInfo.ArgumentList.Add(_opsAssembly);
        startInfo.ArgumentList.Add("generate-cards");
        startInfo.ArgumentList.Add("--api");
        startInfo.ArgumentList.Add(IssuerPolicy.WorkerBaseUrl);
        startInfo.ArgumentList.Add("--admin-token-file");
        startInfo.ArgumentList.Add(request.AdminCredentialPath);
        startInfo.ArgumentList.Add("--count");
        startInfo.ArgumentList.Add(request.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (request.IsPermanent)
        {
            startInfo.ArgumentList.Add("--permanent");
        }
        else
        {
            startInfo.ArgumentList.Add("--duration-days");
            startInfo.ArgumentList.Add(request.DurationDays!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        startInfo.ArgumentList.Add("--out");
        startInfo.ArgumentList.Add(request.StagingFile);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start()) return Failed(OpsFailureKind.LaunchFailed);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return Failed(OpsFailureKind.LaunchFailed);
        }

        // Drain both pipes immediately so a verbose error can never deadlock the child.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // The operation is already a timeout; never expose raw process diagnostics.
            }
            return Failed(OpsFailureKind.TimedOut);
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var statusMatch = HttpStatusPattern().Match(stderr);
            if (statusMatch.Success && int.TryParse(statusMatch.Groups[1].Value, out var status))
            {
                if (status == 401) return Failed(OpsFailureKind.Unauthorized);
                if (status == 403) return Failed(OpsFailureKind.Forbidden);
                if (status == 429) return Failed(OpsFailureKind.RateLimited);
                if (status >= 500) return Failed(OpsFailureKind.ServerUnavailable);
            }
            return Failed(stderr.Contains("No such host is known", StringComparison.OrdinalIgnoreCase)
                || stderr.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase)
                || stderr.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
                || stderr.Contains("SSL connection could not be established", StringComparison.OrdinalIgnoreCase)
                ? OpsFailureKind.ConnectionFailed
                : OpsFailureKind.ProcessFailed);
        }

        try
        {
            using var response = JsonDocument.Parse(stdout.Trim());
            var root = response.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("count", out var countElement) || !countElement.TryGetInt32(out var count)
                || !root.TryGetProperty("plaintext_file", out var fileElement) || fileElement.ValueKind != JsonValueKind.String)
            {
                return Failed(OpsFailureKind.InvalidResponse);
            }

            var file = fileElement.GetString();
            if (count != request.Count || string.IsNullOrWhiteSpace(file)
                || !string.Equals(Path.GetFullPath(file), Path.GetFullPath(request.StagingFile), StringComparison.OrdinalIgnoreCase))
            {
                return Failed(OpsFailureKind.InvalidResponse);
            }

            int? days = null;
            if (request.IsPermanent)
            {
                // A perpetual receipt must be explicit and must never carry a
                // numeric expiry masquerading as an unlimited duration.
                if (!root.TryGetProperty("permanent", out var permanentElement) || permanentElement.ValueKind != JsonValueKind.True
                    || !root.TryGetProperty("duration_seconds", out var secondsElement) || secondsElement.ValueKind != JsonValueKind.Null)
                    return Failed(OpsFailureKind.InvalidResponse);
            }
            else
            {
                if (root.TryGetProperty("permanent", out var permanentElement) && permanentElement.ValueKind != JsonValueKind.False)
                    return Failed(OpsFailureKind.InvalidResponse);
                if (!root.TryGetProperty("duration_days", out var daysElement) || !daysElement.TryGetInt32(out var parsedDays)
                    || parsedDays != request.DurationDays!.Value)
                    return Failed(OpsFailureKind.InvalidResponse);
                days = parsedDays;
            }

            return new OpsGenerationResult(true, count, days, Path.GetFullPath(file), OpsFailureKind.None);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return Failed(OpsFailureKind.InvalidResponse);
        }
    }

    private static OpsGenerationResult Failed(OpsFailureKind kind) => new(false, 0, null, null, kind);

    [GeneratedRegex(@"HTTP\s+(\d{3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpStatusPattern();
}

public sealed class OpsLaunchException : Exception
{
    public OpsLaunchException(string message) : base(message) { }
}

public static class OpsLocator
{
    public static string? FindPackagedOpsExecutable()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        // Only the explicit packaged layout opts into direct execution. Ordinary build output keeps
        // using the DLL through dotnet.exe so Debug/Release builds continue to work side by side.
        var packaged = Path.Combine(baseDirectory, "ops", "ZeroToolbox.Ops.exe");
        return File.Exists(packaged) ? packaged : null;
    }

    public static string? FindOpsAssembly()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        var adjacent = new[]
        {
            Path.Combine(baseDirectory, "ops", "ZeroToolbox.Ops.dll"),
            Path.Combine(baseDirectory, "ZeroToolbox.Ops.dll"),
        };
        foreach (var path in adjacent)
            if (File.Exists(path)) return path;

        // Running from ops\ZeroToolbox.IssuerPanel\bin\<configuration>\<tfm>.
        for (var directory = new DirectoryInfo(baseDirectory); directory is not null; directory = directory.Parent)
        {
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var candidate = Path.Combine(directory.FullName, "ops", "ZeroToolbox.Ops", "bin", configuration,
                    "net10.0-windows", "ZeroToolbox.Ops.dll");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    public static string? FindDotnetHost()
    {
        var candidates = new List<string>();
        try
        {
            var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
            for (var directory = new DirectoryInfo(runtimeDirectory); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "dotnet.exe");
                if (File.Exists(candidate)) { candidates.Add(candidate); break; }
            }
        }
        catch
        {
            // Fall through to conventional installation locations.
        }

        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot)) candidates.Add(Path.Combine(dotnetRoot, "dotnet.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"));
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)
            && string.Equals(Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            candidates.Add(processPath);
        return candidates.FirstOrDefault(File.Exists);
    }
}
