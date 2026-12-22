using System.Reflection;
using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.App;

internal static class Program
{
    public static string CurrentVersion
    {
        get
        {
            var value = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
            return value.Split('+')[0];
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var parsed = ParseArgs(args);
        if (parsed.ContainsKey("self-test")) return SelfTest(parsed);
        if (parsed.TryGetValue("cli", out var command))
            return RunCliAsync(command!, parsed).GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        try
        {
            var apiBase = ResolveApi(parsed);
            using var api = new ApiClient(apiBase);
            var root = ResolveRoot(parsed);
            Application.Run(new MainForm(api, new InstallLayout(root), new LocalStore(root), CurrentVersion));
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("客户端启动失败：" + ex.Message, "ZeroToolbox", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static string ResolveRoot(Dictionary<string, string?> args)
    {
        if (args.TryGetValue("data-dir", out var dir) && !string.IsNullOrWhiteSpace(dir)) return Path.GetFullPath(dir);
        var env = Environment.GetEnvironmentVariable("ZEROTOOLBOX_HOME");
        return !string.IsNullOrWhiteSpace(env) ? Path.GetFullPath(env)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZeroToolbox");
    }

    private static string ResolveApi(Dictionary<string, string?> args)
    {
        if (args.TryGetValue("api", out var fromArgs) && !string.IsNullOrWhiteSpace(fromArgs)) return fromArgs;
        var env = Environment.GetEnvironmentVariable("ZEROTOOLBOX_API_BASE");
        return !string.IsNullOrWhiteSpace(env) ? env : BuildConfig.DefaultApiBaseUrl;
    }

    internal static Dictionary<string, string?> ParseArgs(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (!raw.StartsWith("--", StringComparison.Ordinal)) continue;
            var key = raw[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                result[key] = args[++i];
            else result[key] = null;
        }
        return result;
    }

    private static int SelfTest(Dictionary<string, string?> args)
    {
        try
        {
            var expected = args.GetValueOrDefault("expected-version");
            if (!string.IsNullOrWhiteSpace(expected) && expected != CurrentVersion)
                throw new InvalidOperationException($"version mismatch: exe={CurrentVersion} expected={expected}");
            if (!typeof(MainForm).IsSubclassOf(typeof(Form)) || !typeof(UpdateSignature).Assembly.GetName().Name!.Contains("Core"))
                throw new InvalidOperationException("runtime components unavailable");
            var root = ResolveRoot(args);
            var probeDir = Path.Combine(root, "updates");
            Directory.CreateDirectory(probeDir);
            var probe = Path.Combine(probeDir, ".selftest-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            if (File.ReadAllText(probe) != "ok") throw new IOException("storage readback failed");
            File.Delete(probe);
            Console.WriteLine($"SELF_TEST_OK {CurrentVersion}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("SELF_TEST_FAIL " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunCliAsync(string command, Dictionary<string, string?> args)
    {
        try
        {
            var root = ResolveRoot(args);
            var api = args.GetValueOrDefault("api") is { Length: > 0 } a ? a : ResolveApi(args);
            using var client = new ApiClient(api);
            var store = new LocalStore(root);
            var licenses = new LicenseService(client, store);
            object payload;
            switch (command)
            {
                case "activate":
                    var card = args.GetValueOrDefault("card") ?? Environment.GetEnvironmentVariable("ZEROTOOLBOX_CARD");
                    var license = await licenses.ActivateAsync(card ?? "", CurrentVersion);
                    payload = new { ok = true, license, install_id = store.LoadOrCreate().InstallId, version = CurrentVersion };
                    break;
                case "check":
                    var checkedLicense = await licenses.CheckAsync(CurrentVersion);
                    payload = new { ok = true, license = checkedLicense, version = CurrentVersion };
                    break;
                case "update-check":
                    var found = await UpdateInstaller.CheckAsync(client, RequireToken(store), store.LoadOrCreate().InstallId,
                        CurrentVersion, BuildConfig.PinnedUpdatePublicKeySpkiBase64);
                    payload = new { ok = true, update_available = found is not null, verified = found is not null, mandatory = found?.Mandatory ?? false, version = found?.Manifest.Version };
                    break;
                case "update-apply":
                    var currentLicense = await licenses.CheckAsync(CurrentVersion);
                    var update = await UpdateInstaller.CheckAsync(client, RequireToken(store), store.LoadOrCreate().InstallId,
                        CurrentVersion, BuildConfig.PinnedUpdatePublicKeySpkiBase64);
                    if (update is null) { payload = new { ok = true, update_available = false, installed = false, version = CurrentVersion }; break; }
                    var layout = new InstallLayout(root);
                    var archive = await UpdateInstaller.DownloadAsync(layout, update);
                    var result = await UpdateInstaller.ApplyAsync(layout, update, archive);
                    payload = new { ok = true, update_available = true, installed = true, mandatory = update.Mandatory, result, license = currentLicense };
                    break;
                default: throw new ArgumentException("未知 CLI 命令：" + command);
            }
            Console.WriteLine(JsonSerializer.Serialize(payload, WireJson.Options));
            return 0;
        }
        catch (Exception ex)
        {
            var code = ex switch
            {
                ApiException ax => ax.Code,
                LicenseRejectedException lx => lx.Code,
                UpdateVerificationException => "update_verification_failed",
                UpdateInstallException => "update_install_failed",
                HttpRequestException => "network_error",
                TaskCanceledException => "network_timeout",
                ArgumentException => "invalid_argument",
                _ => "unexpected_error",
            };
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = new { code, message = ex.Message } }, WireJson.Options));
            return 1;
        }
    }

    private static string RequireToken(LocalStore store) =>
        store.LoadToken() ?? throw new LicenseRejectedException("not_activated", "本机尚未激活。");
}
