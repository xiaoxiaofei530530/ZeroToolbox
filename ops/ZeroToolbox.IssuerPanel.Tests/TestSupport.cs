using System.Diagnostics;
using System.IO;
using System.Reflection;
using ZeroToolbox.IssuerPanel.Services;

namespace ZeroToolbox.IssuerPanel.Tests;

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'.");
    }
}

internal sealed class FakeIssuer : ICardIssuer
{
    private readonly Func<OpsGenerationRequest, CancellationToken, Task<OpsGenerationResult>> _handler;

    public FakeIssuer(Func<OpsGenerationRequest, CancellationToken, Task<OpsGenerationResult>> handler) =>
        _handler = handler;

    public int Calls { get; private set; }
    public OpsGenerationRequest? LastRequest { get; private set; }

    public Task<OpsGenerationResult> GenerateAsync(OpsGenerationRequest request, CancellationToken cancellationToken = default)
    {
        Calls++;
        LastRequest = request;
        return _handler(request, cancellationToken);
    }
}

/// <summary>
/// Stand-in Ops host for testing the real child-process adapter without contacting any server.
/// The test executable is started by the same dotnet host and CLI shape as ZeroToolbox.Ops.dll.
/// </summary>
internal static class FakeOpsHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        var mode = Environment.GetEnvironmentVariable("ZT_ISSUER_TEST_OPS_MODE") ?? string.Empty;
        var staging = ValueAfter(args, "--out");
        var count = int.Parse(ValueAfter(args, "--count"));
        var permanent = args.Contains("--permanent", StringComparer.Ordinal);
        var days = permanent ? 0 : int.Parse(ValueAfter(args, "--duration-days"));
        if (permanent && args.Contains("--duration-days", StringComparer.Ordinal))
            throw new ArgumentException("Synthetic contract: permanent and finite flags are mutually exclusive.");

        string SuccessJson(object file, int actualCount = -1, int actualDays = -1) =>
            permanent
                ? System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true,
                    count = actualCount < 0 ? count : actualCount,
                    duration_seconds = (long?)null,
                    permanent = true,
                    validity = "permanent",
                    plaintext_file = file,
                })
                : System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true,
                    count = actualCount < 0 ? count : actualCount,
                    duration_days = actualDays < 0 ? days : actualDays,
                    duration_seconds = (long?)(actualDays < 0 ? days : actualDays) * 86400,
                    permanent = false,
                    plaintext_file = file,
                });

        switch (mode)
        {
            case "success":
            case "noisy-success":
                File.WriteAllText(staging, permanent
                    ? "id,card_code,duration_seconds\nsynthetic-id,SYNTHETIC-ONLY-PERMANENT,永久\n"
                    : "id,card_code,duration_seconds\nsynthetic-id,SYNTHETIC-ONLY,2592000\n");
                if (mode == "noisy-success")
                {
                    Console.Error.Write(new string('E', 131072));
                    Console.Error.Write("benign diagnostic tail");
                }
                Console.WriteLine(SuccessJson(staging));
                return 0;
            case "no-file":
                Console.WriteLine(SuccessJson(staging));
                return 0;
            case "mismatch-count":
                Console.WriteLine(SuccessJson(staging, actualCount: count + 1));
                return 0;
            case "permanent-false":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true, count, duration_seconds = (long?)null, permanent = false, plaintext_file = staging,
                }));
                return 0;
            case "permanent-number-expiry":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true, count, duration_seconds = (long?)2592000, permanent = true, plaintext_file = staging,
                }));
                return 0;
            case "permanent-missing-flag":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true, count, duration_seconds = (long?)null, plaintext_file = staging,
                }));
                return 0;
            case "permanent-missing-duration":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true, count, permanent = true, plaintext_file = staging,
                }));
                return 0;
            case "finite-labeled-permanent":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true, count, duration_days = days, duration_seconds = (long?)days * 86400, permanent = true, plaintext_file = staging,
                }));
                return 0;
            case "mismatch-days":
                Console.WriteLine(SuccessJson(staging, actualDays: days + 1));
                return 0;
            case "mismatch-path":
                Console.WriteLine(SuccessJson(staging + ".other"));
                return 0;
            case "invalid-json":
                Console.WriteLine("not a json response");
                return 0;
            case "false-ok":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = false, count, duration_days = days, plaintext_file = staging,
                }));
                return 0;
            case "http-401":
            case "http-403":
            case "http-429":
            case "http-500":
            case "http-503":
            case "http-404":
            {
                var status = mode["http-".Length..];
                Console.Error.WriteLine($"ERROR: HTTP {status}: synthetic server error");
                return 1;
            }
            case "dns":
                Console.Error.WriteLine("ERROR: No such host is known. synthetic");
                return 1;
            case "refused":
                Console.Error.WriteLine("ERROR: No connection could be made because the target machine actively refused it. (Connection refused)");
                return 1;
            case "ssl":
                Console.Error.WriteLine("ERROR: The SSL connection could not be established. synthetic");
                return 1;
            case "generic-error":
                Console.Error.WriteLine("ERROR: synthetic-private-detail-must-not-escape");
                return 7;
            case "timeout":
            {
                var pidFile = Environment.GetEnvironmentVariable("ZT_ISSUER_TEST_PID_FILE");
                if (!string.IsNullOrWhiteSpace(pidFile))
                {
                    File.WriteAllText(pidFile, Environment.ProcessId.ToString());
                }
                await Task.Delay(TimeSpan.FromSeconds(30));
                return 0;
            }
            default:
                Console.Error.WriteLine("ERROR: unknown synthetic Ops mode");
                return 9;
        }
    }

    private static string ValueAfter(string[] args, string option)
    {
        var index = Array.IndexOf(args, option);
        if (index < 0 || index + 1 >= args.Length) throw new ArgumentException($"Missing {option}.");
        return args[index + 1];
    }
}

internal static class TempSpace
{
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "zt-issuer-tests-" + Guid.NewGuid().ToString("N"));

    public static string NewDirectory(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public static string Credential(string directory, string name = "admin-token.txt")
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "fixture-not-a-real-admin-credential");
        return path;
    }
}
