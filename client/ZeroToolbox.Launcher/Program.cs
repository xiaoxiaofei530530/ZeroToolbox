using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.Launcher;

internal static class Program
{
    private static int Main(string[] args)
    {
        var parsed = Parse(args);
        var root = parsed.GetValueOrDefault("data-dir") is { Length: > 0 } d ? d
            : Environment.GetEnvironmentVariable("ZEROTOOLBOX_HOME") is { Length: > 0 } e ? e
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZeroToolbox");
        var layout = new InstallLayout(root);
        try
        {
            layout.EnsureDirectories();
            var rolledBack = RecoveryService.RecoverPending(layout);
            var bootstrapped = EnsureBootstrapped(layout);
            var current = ChooseRunnable(layout);
            if (current is null)
            {
                Console.Error.WriteLine("No runnable ZeroToolbox version found.");
                return 2;
            }
            if (parsed.ContainsKey("recover-only") || parsed.ContainsKey("current-version"))
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = true, version = current.Version, previous = current.Previous,
                    rolled_back = rolledBack, bootstrapped, exe = layout.AppExe(current.Version),
                }, WireJson.Options));
                return 0;
            }
            var psi = new ProcessStartInfo
            {
                FileName = layout.AppExe(current.Version),
                WorkingDirectory = layout.VersionDir(current.Version),
                UseShellExecute = false,
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            if (!parsed.ContainsKey("data-dir")) { psi.ArgumentList.Add("--data-dir"); psi.ArgumentList.Add(layout.Root); }
            var child = Process.Start(psi);
            return child is null ? 3 : 0;
        }
        catch (Exception ex)
        {
            InstallLog.Write(layout, "launcher_error " + ex.GetType().Name + ": " + ex.Message);
            Console.Error.WriteLine("Launcher error: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// First run from the downloaded bundle: seed the managed version store from
    /// the files shipped next to this launcher. Later starts never overwrite an
    /// existing pointer, so recovery and rollback stay in control.
    /// </summary>
    private static bool EnsureBootstrapped(InstallLayout layout)
    {
        if (File.Exists(layout.CurrentPath)) return false;
        var informational = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = informational.IndexOf('+');
        if (plus >= 0) informational = informational[..plus];
        if (!SemVer.TryParse(informational, out var version)) return false;
        var sourceDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var targetDir = Path.GetFullPath(layout.VersionDir(version.Text)).TrimEnd(Path.DirectorySeparatorChar);
        var sourceExe = Path.Combine(sourceDir, "ZeroToolbox.exe");
        if (!File.Exists(sourceExe)) return false;
        if (!string.Equals(sourceDir, targetDir, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(targetDir);
            foreach (var source in Directory.GetFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
                File.Copy(source, Path.Combine(targetDir, Path.GetFileName(source)), true);
        }
        layout.WriteCurrent(new CurrentPointer(version.Text, string.Empty, Path.Combine("versions", version.Text)));
        layout.WriteHealthy(new HealthyPointer(version.Text, DateTimeOffset.UtcNow.ToString("O")));
        InstallLog.Write(layout, $"launcher_bootstrapped version={version.Text}");
        return true;
    }

    private static CurrentPointer? ChooseRunnable(InstallLayout layout)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var current = layout.ReadCurrent();
            if (current is null) return null;
            if (!SemVer.TryParse(current.Version, out _)) return null;
            if (File.Exists(layout.AppExe(current.Version))) return current;
            if (string.IsNullOrWhiteSpace(current.Previous) || !SemVer.TryParse(current.Previous, out _) ||
                !File.Exists(layout.AppExe(current.Previous))) return null;
            InstallLog.Write(layout, $"launcher_fallback missing={current.Version} fallback={current.Previous}");
            layout.WriteCurrent(new CurrentPointer(current.Previous, string.Empty, Path.Combine("versions", current.Previous)));
            layout.WriteHealthy(new HealthyPointer(current.Previous, DateTimeOffset.UtcNow.ToString("O")));
        }
        return null;
    }

    private static Dictionary<string, string?> Parse(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            var key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) result[key] = args[++i];
            else result[key] = null;
        }
        return result;
    }
}
