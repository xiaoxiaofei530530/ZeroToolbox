using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using ZeroToolbox.IssuerPanel.Services;
using ZeroToolbox.IssuerPanel.Tests;

if (args.Length > 0 && args[0] == "generate-cards")
{
    // The production adapter starts a child with this exact argument shape.
    return await FakeOpsHost.RunAsync(args);
}

var passed = 0;
var failed = 0;
var root = TempSpace.Root;
Directory.CreateDirectory(root);

async Task Run(string name, Func<Task> body)
{
    try
    {
        await body();
        passed++;
        Console.WriteLine("PASS  " + name);
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine("FAIL  " + name + " -> " + ex.Message);
    }
}

try
{
    await Run("validator: valid defaults and inclusive boundaries", () =>
    {
        var dir = TempSpace.NewDirectory("validator-bounds");
        var cred = TempSpace.Credential(dir);
        var output = Path.Combine(dir, "new-file.csv");
        foreach (var (count, days) in new[] { (1, 1), (10, 30), (500, 36500), (500, 7) })
        {
            var result = IssuerValidator.Validate(count.ToString(), days.ToString(), cred, output);
            Check.True(result.IsValid, $"valid input rejected: {count}/{days}: {result.Failure?.Message}");
            Check.Equal(count, result.Request!.Count, "parsed count");
            Check.Equal(days, result.Request.DurationDays, "parsed days");
            Check.Equal(cred, result.Request.CredentialPath, "normalized credential");
            Check.Equal(output, result.Request.OutputPath, "normalized output");
        }
        Check.True(!File.Exists(output), "validation must not create the output");
        return Task.CompletedTask;
    });

    await Run("validator: permanent option is explicit and ignores finite duration text", () =>
    {
        var dir = TempSpace.NewDirectory("validator-permanent");
        var cred = TempSpace.Credential(dir);
        var output = Path.Combine(dir, "perpetual.csv");
        foreach (var stale in new string?[] { "30", "", "not-a-duration", "99999999999" })
        {
            var result = IssuerValidator.Validate("10", stale, cred, output, permanent: true);
            Check.True(result.IsValid, $"permanent request rejected: {result.Failure?.Message}");
            Check.True(result.Request!.IsPermanent, "permanent request flag lost");
            Check.True(result.Request.DurationDays is null, "permanent request invented finite days");
            Check.Equal(10, result.Request.Count, "permanent count");
            Check.Equal(output, result.Request.OutputPath, "permanent output");
        }
        var withoutFlag = IssuerValidator.Validate("10", "not-a-duration", cred, output);
        Check.True(!withoutFlag.IsValid && withoutFlag.Request is null && withoutFlag.Failure!.Field == IssuerField.DurationDays,
            "invalid finite duration is never silently treated as permanent");
        var invalidCredential = IssuerValidator.Validate("10", "30", Path.Combine(dir, "missing.txt"), output, permanent: true);
        Check.True(!invalidCredential.IsValid && invalidCredential.Failure!.Field == IssuerField.CredentialPath, "permanent still requires a credential path");
        return Task.CompletedTask;
    });

    await Run("validator: trims surrounding whitespace and accepts uppercase CSV extension", () =>
    {
        var dir = TempSpace.NewDirectory("validator-normalization");
        var cred = TempSpace.Credential(dir);
        var raw = "  " + Path.Combine(dir, "delivery.CSV") + "  ";
        var result = IssuerValidator.Validate(" 010 ", " 90 ", "  " + cred + "  ", raw);
        Check.True(result.IsValid, result.Failure?.Message ?? "unexpected failure");
        Check.Equal(10, result.Request!.Count, "count");
        Check.Equal(90, result.Request.DurationDays, "days");
        Check.Equal(Path.GetFullPath(Path.Combine(dir, "delivery.CSV")), result.Request.OutputPath, "output");
        return Task.CompletedTask;
    });

    await Run("validator: rejects bad credential paths without creating files", () =>
    {
        var dir = TempSpace.NewDirectory("validator-credential");
        var output = Path.Combine(dir, "new.csv");
        var cases = new (string? Admin, string Expected)[]
        {
            (null, "请选择管理员凭据文件"),
            ("", "请选择管理员凭据文件"),
            ("   ", "请选择管理员凭据文件"),
            ("admin-token.txt", "必须是完整路径"),
            (Path.Combine(dir, "missing.txt"), "管理员凭据文件不存在"),
            (dir, "管理员凭据文件不存在"),
        };
        foreach (var (admin, expected) in cases)
        {
            var result = IssuerValidator.Validate("10", "30", admin, output);
            Check.True(!result.IsValid, "invalid credential accepted");
            Check.Equal(IssuerField.CredentialPath, result.Failure!.Field, "failure field");
            Check.True(result.Failure.Message.Contains(expected), $"missing message '{expected}': {result.Failure.Message}");
        }
        return Task.CompletedTask;
    });

    await Run("validator: enforces integer count 1..500", () =>
    {
        var dir = TempSpace.NewDirectory("validator-count");
        var cred = TempSpace.Credential(dir);
        var output = Path.Combine(dir, "new.csv");
        foreach (var value in new string?[] { null, "", " ", "0", "-1", "501", "+1", "1.0", "1e2", "abc", "2147483648" })
        {
            var result = IssuerValidator.Validate(value, "30", cred, output);
            Check.True(!result.IsValid, $"invalid count accepted: '{value}'");
            Check.Equal(IssuerField.Count, result.Failure!.Field, $"failure field for '{value}'");
            Check.True(result.Failure.Message.Contains("1–500"), "count range message");
        }
        return Task.CompletedTask;
    });

    await Run("validator: enforces custom integer days 1..36500", () =>
    {
        var dir = TempSpace.NewDirectory("validator-days");
        var cred = TempSpace.Credential(dir);
        var output = Path.Combine(dir, "new.csv");
        foreach (var value in new string?[] { null, "", " ", "0", "-1", "36501", "+30", "30.0", "30d", "99999999999" })
        {
            var result = IssuerValidator.Validate("10", value, cred, output);
            Check.True(!result.IsValid, $"invalid duration accepted: '{value}'");
            Check.Equal(IssuerField.DurationDays, result.Failure!.Field, $"failure field for '{value}'");
            Check.True(result.Failure.Message.Contains("1–36500"), "duration range message");
        }
        return Task.CompletedTask;
    });

    await Run("validator: rejects invalid, existing, colliding, and inaccessible output paths", () =>
    {
        var dir = TempSpace.NewDirectory("validator-output");
        var credTxt = TempSpace.Credential(dir);
        var credCsv = TempSpace.Credential(dir, "credentials.csv");
        var existing = Path.Combine(dir, "existing.csv");
        File.WriteAllText(existing, "do-not-touch");
        var directoryTarget = Path.Combine(dir, "folder.csv");
        Directory.CreateDirectory(directoryTarget);
        var cases = new (string Admin, string? Output, string Expected)[]
        {
            (credTxt, null, "请选择本次 CSV 的保存位置"),
            (credTxt, "", "请选择本次 CSV 的保存位置"),
            (credTxt, "delivery.csv", "必须是完整路径"),
            (credTxt, Path.Combine(dir, "delivery.txt"), "必须使用 .csv 扩展名"),
            (credTxt, Path.Combine(dir, "delivery.csv.exe"), "必须使用 .csv 扩展名"),
            (credTxt, Path.Combine(dir, "missing", "delivery.csv"), "保存目录不存在"),
            (credTxt, Path.Combine(dir, "delivery.csv") + ":stream", "必须使用 .csv 扩展名"),
            (credTxt, existing, "拒绝覆盖"),
            (credTxt, directoryTarget, "拒绝覆盖"),
            (credCsv, credCsv, "不能与管理员凭据文件相同"),
        };
        foreach (var (admin, output, expected) in cases)
        {
            var result = IssuerValidator.Validate("10", "30", admin, output);
            Check.True(!result.IsValid, $"invalid output accepted: '{output}'");
            Check.Equal(IssuerField.OutputPath, result.Failure!.Field, $"failure field for '{output}'");
            Check.True(result.Failure.Message.Contains(expected), $"missing message '{expected}': {result.Failure.Message}");
        }
        Check.Equal("do-not-touch", File.ReadAllText(existing), "existing output changed");
        Check.Equal("fixture-not-a-real-admin-credential", File.ReadAllText(credCsv), "CSV credential changed");
        return Task.CompletedTask;
    });

    await Run("issuance: successful handoff uses staging, returns only a receipt, and renames atomically", async () =>
    {
        var dir = TempSpace.NewDirectory("issue-success");
        var cred = TempSpace.Credential(dir);
        var target = Path.Combine(dir, "交付 卡密.csv");
        const string plaintext = "id,card_code,duration_seconds\nsynthetic-id,SYNTHETIC-ONLY,2592000\n";
        OpsGenerationRequest? observed = null;
        var fake = new FakeIssuer((request, ct) =>
        {
            observed = request;
            Check.Equal(3, request.Count, "forwarded count");
            Check.Equal(30, request.DurationDays, "forwarded days");
            Check.Equal(Path.GetFullPath(cred), request.AdminCredentialPath, "forwarded credential path");
            Check.True(!File.Exists(target), "final file must not exist before Ops returns");
            Check.True(!File.Exists(request.StagingFile), "staging path should be new");
            Check.Equal(dir, Path.GetDirectoryName(request.StagingFile), "staging must share destination directory");
            Check.True(Path.GetFileName(request.StagingFile).StartsWith(".zerotoolbox-", StringComparison.Ordinal), "staging prefix");
            Check.True(request.StagingFile.EndsWith(".pending", StringComparison.Ordinal), "staging suffix");
            File.WriteAllText(request.StagingFile, plaintext, new UTF8Encoding(false));
            return Task.FromResult(new OpsGenerationResult(true, request.Count, request.DurationDays, request.StagingFile, OpsFailureKind.None));
        });
        var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(3, 30, cred, target));
        Check.True(outcome.Success, outcome.Message);
        Check.Equal(IssuanceError.None, outcome.Error, "error");
        Check.Equal(1, fake.Calls, "fake calls");
        Check.True(observed is not null, "issuer not called");
        var receipt = outcome.Receipt ?? throw new InvalidOperationException("missing receipt");
        Check.Equal(3, receipt.Count, "receipt count");
        Check.Equal(30, receipt.DurationDays, "receipt days");
        Check.Equal(target, receipt.CsvPath, "receipt file");
        Check.Equal(dir, receipt.FolderPath, "receipt folder");
        Check.Equal(plaintext, File.ReadAllText(target, Encoding.UTF8), "delivered plaintext");
        Check.True(!File.Exists(observed!.StagingFile), "staging must be renamed away");
        Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, "pending files left");
        return;
    });

    await Run("issuance: permanent request stays explicit and delivers a permanent receipt", async () =>
    {
        var dir = TempSpace.NewDirectory("issue-permanent");
        var cred = TempSpace.Credential(dir);
        var target = Path.Combine(dir, "永久交付.csv");
        const string plaintext = "id,card_code,duration_seconds\nsynthetic-id,SYNTHETIC-ONLY-PERMANENT,永久\n";
        var fake = new FakeIssuer((request, _) =>
        {
            Check.True(request.IsPermanent && request.DurationDays is null, "Ops request did not carry the permanent option");
            Check.Equal(2, request.Count, "permanent forwarded count");
            File.WriteAllText(request.StagingFile, plaintext, new UTF8Encoding(false));
            return Task.FromResult(new OpsGenerationResult(true, request.Count, null, request.StagingFile, OpsFailureKind.None));
        });
        var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(2, null, cred, target));
        Check.True(outcome.Success, outcome.Message);
        var receipt = outcome.Receipt ?? throw new InvalidOperationException("missing permanent receipt");
        Check.True(receipt.IsPermanent && receipt.DurationDays is null, "receipt invented a finite duration");
        Check.Equal(2, receipt.Count, "permanent receipt count");
        Check.Equal(plaintext, File.ReadAllText(target, Encoding.UTF8), "permanent CSV delivered unchanged");
        Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, "permanent staging left behind");
    });

    await Run("issuance: rejects every invalid typed request before calling Ops", async () =>
    {
        var dir = TempSpace.NewDirectory("issue-invalid");
        var cred = TempSpace.Credential(dir);
        var target = Path.Combine(dir, "fresh.csv");
        var existing = Path.Combine(dir, "existing.csv");
        File.WriteAllText(existing, "sentinel");
        var fake = new FakeIssuer((_, _) => throw new InvalidOperationException("issuer must not be called"));
        var service = new CardIssuanceService(fake);
        var invalid = new[]
        {
            new IssuerRequest(0, 30, cred, target),
            new IssuerRequest(501, 30, cred, target),
            new IssuerRequest(10, 0, cred, target),
            new IssuerRequest(10, 36501, cred, target),
            new IssuerRequest(10, null, cred + ".missing", target),
            new IssuerRequest(10, null, cred, existing),
            new IssuerRequest(10, 30, cred + ".missing", target),
            new IssuerRequest(10, 30, cred, existing),
            new IssuerRequest(10, 30, cred, Path.Combine(dir, "missing", "fresh.csv")),
        };
        foreach (var request in invalid)
        {
            var outcome = await service.IssueAsync(request);
            Check.True(!outcome.Success, "invalid request unexpectedly succeeded");
            Check.Equal(IssuanceError.InvalidRequest, outcome.Error, "error kind");
            Check.True(outcome.Message.Length > 0, "no error message");
            Check.True(outcome.Receipt is null, "receipt for rejected request");
        }
        Check.Equal(0, fake.Calls, "Ops calls for invalid requests");
        Check.Equal("sentinel", File.ReadAllText(existing), "existing file modified");
        Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, "pending files left");
        return;
    });

    await Run("issuance: refuses an existing target before any Ops invocation", async () =>
    {
        var dir = TempSpace.NewDirectory("issue-existing");
        var cred = TempSpace.Credential(dir);
        var target = Path.Combine(dir, "already-there.csv");
        File.WriteAllText(target, "original-delivery");
        var fake = new FakeIssuer((_, _) => throw new InvalidOperationException("issuer must not be called"));
        var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(10, 30, cred, target));
        Check.Equal(IssuanceError.InvalidRequest, outcome.Error, "error kind");
        Check.Equal(0, fake.Calls, "Ops calls");
        Check.Equal("original-delivery", File.ReadAllText(target), "existing target overwritten");
        return;
    });

    await Run("issuance: maps every Ops failure and removes its partial staging file", async () =>
    {
        var cases = new (OpsFailureKind Ops, IssuanceError Expected)[]
        {
            (OpsFailureKind.Unauthorized, IssuanceError.Unauthorized),
            (OpsFailureKind.Forbidden, IssuanceError.Forbidden),
            (OpsFailureKind.RateLimited, IssuanceError.RateLimited),
            (OpsFailureKind.ServerUnavailable, IssuanceError.ServerUnavailable),
            (OpsFailureKind.ConnectionFailed, IssuanceError.ConnectionFailed),
            (OpsFailureKind.TimedOut, IssuanceError.TimedOut),
            (OpsFailureKind.LaunchFailed, IssuanceError.OpsUnavailable),
            (OpsFailureKind.InvalidResponse, IssuanceError.InvalidResponse),
            (OpsFailureKind.ProcessFailed, IssuanceError.ProcessFailed),
            ((OpsFailureKind)999, IssuanceError.ProcessFailed),
        };
        foreach (var (opsFailure, expected) in cases)
        {
            var dir = TempSpace.NewDirectory("issue-map-" + opsFailure);
            var cred = TempSpace.Credential(dir);
            var target = Path.Combine(dir, "never-delivered.csv");
            var fake = new FakeIssuer((request, _) =>
            {
                File.WriteAllText(request.StagingFile, "private partial plaintext");
                return Task.FromResult(new OpsGenerationResult(false, 0, 0, null, opsFailure));
            });
            var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(1, 30, cred, target));
            Check.True(!outcome.Success, $"failure {opsFailure} reported success");
            Check.Equal(expected, outcome.Error, $"mapped error for {opsFailure}");
            Check.True(outcome.Receipt is null, "receipt on failure");
            Check.True(outcome.Message.Length > 10 && !outcome.Message.Contains(dir), "unsafe or missing failure message");
            Check.True(!File.Exists(target), "failed issuance created target");
            Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, $"staging left after {opsFailure}");
        }
        return;
    });

    await Run("issuance: launch error, timeout, unexpected exception, missing output, and empty output deliver nothing", async () =>
    {
        var modes = new[] { "launch", "canceled", "unexpected", "missing", "empty" };
        foreach (var mode in modes)
        {
            var dir = TempSpace.NewDirectory("issue-exception-" + mode);
            var cred = TempSpace.Credential(dir);
            var target = Path.Combine(dir, "never-delivered.csv");
            OpsGenerationResult? result = null;
            var fake = new FakeIssuer((request, _) =>
            {
                switch (mode)
                {
                    case "launch": throw new OpsLaunchException("synthetic launch failure");
                    case "canceled": throw new OperationCanceledException();
                    case "unexpected": throw new InvalidOperationException("synthetic-private-detail-must-not-escape");
                    case "missing": result = new OpsGenerationResult(true, 1, 30, request.StagingFile, OpsFailureKind.None); break;
                    case "empty": File.WriteAllBytes(request.StagingFile, Array.Empty<byte>()); result = new OpsGenerationResult(true, 1, 30, request.StagingFile, OpsFailureKind.None); break;
                }
                return Task.FromResult(result!);
            });
            var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(1, 30, cred, target));
            var expected = mode switch
            {
                "launch" => IssuanceError.OpsUnavailable,
                "canceled" => IssuanceError.TimedOut,
                "unexpected" => IssuanceError.Unexpected,
                _ => IssuanceError.OutputNotProduced,
            };
            Check.Equal(expected, outcome.Error, $"error for {mode}");
            Check.True(!outcome.Success && outcome.Receipt is null, $"unexpected success for {mode}");
            Check.True(!outcome.Message.Contains("synthetic-private-detail-must-not-escape"), "raw exception leaked");
            Check.True(!File.Exists(target), $"target written for {mode}");
            Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, $"staging left for {mode}");
        }
        return;
    });

    await Run("issuance: a target occupied during the network call stays untouched and staging is discarded", async () =>
    {
        foreach (var asDirectory in new[] { false, true })
        {
            var dir = TempSpace.NewDirectory(asDirectory ? "issue-race-dir" : "issue-race-file");
            var cred = TempSpace.Credential(dir);
            var target = Path.Combine(dir, "contended.csv");
            string? stagingSeen = null;
            var fake = new FakeIssuer((request, _) =>
            {
                stagingSeen = request.StagingFile;
                File.WriteAllText(request.StagingFile, "new-generated-plaintext");
                if (asDirectory) Directory.CreateDirectory(target); else File.WriteAllText(target, "winner-content");
                return Task.FromResult(new OpsGenerationResult(true, request.Count, request.DurationDays, request.StagingFile, OpsFailureKind.None));
            });
            var outcome = await new CardIssuanceService(fake).IssueAsync(new IssuerRequest(1, 30, cred, target));
            Check.Equal(IssuanceError.OutputConflictAfterIssue, outcome.Error, "race error");
            Check.True(outcome.Message.Contains("可能已生成"), "uncertain issued result not disclosed");
            Check.True(outcome.Receipt is null, "receipt on conflict");
            if (asDirectory) Check.True(Directory.Exists(target) && !File.Exists(target), "winning directory removed");
            else Check.True(!Directory.Exists(target) && File.ReadAllText(target) == "winner-content", "winner file overwritten");
            Check.True(stagingSeen is not null && !File.Exists(stagingSeen), "losing staging file not discarded");
        }
        return;
    });

    await Run("issuance: concurrent handoffs to one new name allow exactly one atomic winner", async () =>
    {
        var dir = TempSpace.NewDirectory("issue-concurrent");
        var cred = TempSpace.Credential(dir);
        var target = Path.Combine(dir, "same-name.csv");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var fake = new FakeIssuer(async (request, _) =>
        {
            var payload = request.DurationDays == 30 ? "payload-A" : "payload-B";
            await File.WriteAllTextAsync(request.StagingFile, payload, new UTF8Encoding(false));
            if (Interlocked.Increment(ref arrived) == 2) gate.SetResult();
            await gate.Task;
            return new OpsGenerationResult(true, request.Count, request.DurationDays, request.StagingFile, OpsFailureKind.None);
        });
        var service = new CardIssuanceService(fake);
        var first = service.IssueAsync(new IssuerRequest(1, 30, cred, target));
        var second = service.IssueAsync(new IssuerRequest(1, 31, cred, target));
        var outcomes = await Task.WhenAll(first, second);
        Check.Equal(2, fake.Calls, "calls");
        Check.Equal(1, outcomes.Count(o => o.Success), "successful winner count");
        Check.Equal(1, outcomes.Count(o => o.Error == IssuanceError.OutputConflictAfterIssue), "conflict loser count");
        var delivered = File.ReadAllText(target);
        Check.True(delivered is "payload-A" or "payload-B", "unexpected delivered bytes");
        Check.Equal(0, Directory.GetFiles(dir, ".zerotoolbox-*").Length, "losing staging left");
        return;
    });

    var dotnetHost = OpsLocator.FindDotnetHost() ?? throw new InvalidOperationException("dotnet host not found for child-process tests");
    var testAssembly = Assembly.GetEntryAssembly()!.Location;
    var childCounter = 0;

    async Task<(OpsGenerationResult Result, string Staging, string Folder)> InvokeSyntheticOps(
        string mode, TimeSpan? timeout = null, bool permanent = false)
    {
        var dir = TempSpace.NewDirectory($"ops-{mode}-{++childCounter}");
        var staging = Path.Combine(dir, "delivery.pending");
        var cred = TempSpace.Credential(dir);
        Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_OPS_MODE", mode);
        try
        {
            var issuer = new OpsProcessCardIssuer(dotnetHost, testAssembly, timeout ?? TimeSpan.FromSeconds(12));
            var result = await issuer.GenerateAsync(new OpsGenerationRequest(3, permanent ? null : 30, cred, staging));
            return (result, staging, dir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_OPS_MODE", null);
        }
    }

    await Run("process: real stdio handshake accepts valid Ops JSON and drains a noisy stderr pipe", async () =>
    {
        foreach (var mode in new[] { "success", "noisy-success" })
        {
            var (result, staging, _) = await InvokeSyntheticOps(mode);
            Check.True(result.Success, $"synthetic Ops failed in mode {mode}: {result.Failure}");
            Check.Equal(OpsFailureKind.None, result.Failure, "failure kind");
            Check.Equal(3, result.Count, "result count");
            Check.Equal(30, result.DurationDays, "result days");
            Check.Equal(Path.GetFullPath(staging), result.PlaintextFile, "verified staging path");
            Check.True(File.Exists(staging), "synthetic Ops did not write staging");
            File.Delete(staging);
        }
        return;
    });

    await Run("process: rejects malformed or inconsistent success responses", async () =>
    {
        foreach (var mode in new[] { "invalid-json", "false-ok", "mismatch-count", "mismatch-days", "mismatch-path" })
        {
            var (result, staging, _) = await InvokeSyntheticOps(mode);
            Check.Equal(OpsFailureKind.InvalidResponse, result.Failure, $"failure kind for {mode}");
            Check.True(!result.Success && result.PlaintextFile is null, $"invalid response accepted for {mode}");
            Check.True(!File.Exists(staging), "staging unexpectedly created");
        }
        return;
    });

    await Run("process: permanent flag produces a permanent result without finite days", async () =>
    {
        var (result, staging, _) = await InvokeSyntheticOps("success", permanent: true);
        Check.True(result.Success, $"synthetic permanent Ops failed: {result.Failure}");
        Check.Equal(OpsFailureKind.None, result.Failure, "permanent failure kind");
        Check.Equal(3, result.Count, "permanent result count");
        Check.True(result.DurationDays is null, "permanent result invented finite days");
        Check.Equal(Path.GetFullPath(staging), result.PlaintextFile, "verified permanent staging path");
        Check.True(File.ReadAllText(staging).Contains("SYNTHETIC-ONLY-PERMANENT,永久", StringComparison.Ordinal), "synthetic permanent CSV marker");
        File.Delete(staging);
        return;
    });

    await Run("process: rejects contradictory permanent or finite Ops output", async () =>
    {
        foreach (var mode in new[] { "permanent-false", "permanent-number-expiry", "permanent-missing-flag", "permanent-missing-duration", "mismatch-count", "mismatch-path" })
        {
            var (result, staging, _) = await InvokeSyntheticOps(mode, permanent: true);
            Check.Equal(OpsFailureKind.InvalidResponse, result.Failure, $"permanent failure kind for {mode}");
            Check.True(!result.Success && result.PlaintextFile is null && result.DurationDays is null, $"invalid permanent output accepted for {mode}");
            Check.True(!File.Exists(staging), "synthetic invalid permanent output created staging");
        }
        var (finite, finiteStaging, _) = await InvokeSyntheticOps("finite-labeled-permanent");
        Check.Equal(OpsFailureKind.InvalidResponse, finite.Failure, "finite request cannot accept a permanent response");
        Check.True(!finite.Success && finite.PlaintextFile is null, "finite request accepted permanent response");
        Check.True(!File.Exists(finiteStaging), "invalid finite output created staging");
        return;
    });

    await Run("process: classifies HTTP authentication, quota, server, and network failures", async () =>
    {
        var cases = new (string Mode, OpsFailureKind Expected)[]
        {
            ("http-401", OpsFailureKind.Unauthorized),
            ("http-403", OpsFailureKind.Forbidden),
            ("http-429", OpsFailureKind.RateLimited),
            ("http-500", OpsFailureKind.ServerUnavailable),
            ("http-503", OpsFailureKind.ServerUnavailable),
            ("http-404", OpsFailureKind.ProcessFailed),
            ("dns", OpsFailureKind.ConnectionFailed),
            ("refused", OpsFailureKind.ConnectionFailed),
            ("ssl", OpsFailureKind.ConnectionFailed),
            ("generic-error", OpsFailureKind.ProcessFailed),
        };
        foreach (var (mode, expected) in cases)
        {
            var (result, staging, _) = await InvokeSyntheticOps(mode);
            Check.Equal(expected, result.Failure, $"failure kind for {mode}");
            Check.True(!result.Success && result.PlaintextFile is null, $"failure reported success for {mode}");
            Check.True(!File.Exists(staging), "failed child created staging");
        }
        return;
    });

    await Run("process: cannot launch a missing host and reports LaunchFailed", async () =>
    {
        var issuer = new OpsProcessCardIssuer(Path.Combine(root, "missing-host.exe"), testAssembly, TimeSpan.FromSeconds(1));
        var result = await issuer.GenerateAsync(new OpsGenerationRequest(1, 30, "synthetic-credential-path", Path.Combine(root, "unused.pending")));
        Check.Equal(OpsFailureKind.LaunchFailed, result.Failure, "launch failure kind");
        Check.True(!result.Success, "launch failure reported success");
        return;
    });

    await Run("process: timeout kills the child process and returns TimedOut", async () =>
    {
        var dir = TempSpace.NewDirectory("ops-timeout");
        var staging = Path.Combine(dir, "delivery.pending");
        var pidFile = Path.Combine(dir, "child.pid");
        var cred = TempSpace.Credential(dir);
        Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_OPS_MODE", "timeout");
        Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_PID_FILE", pidFile);
        int childPid = 0;
        try
        {
            var issuer = new OpsProcessCardIssuer(dotnetHost, testAssembly, TimeSpan.FromSeconds(2));
            var result = await issuer.GenerateAsync(new OpsGenerationRequest(3, 30, cred, staging));
            Check.Equal(OpsFailureKind.TimedOut, result.Failure, "timeout failure kind");
            Check.True(!result.Success && result.PlaintextFile is null, "timeout reported success");
            Check.True(File.Exists(pidFile), "synthetic child did not start/write its pid");
            childPid = int.Parse(File.ReadAllText(pidFile).Trim());
            var gone = false;
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(3))
            {
                try
                {
                    using var child = Process.GetProcessById(childPid);
                    if (child.HasExited) { gone = true; break; }
                    await Task.Delay(60);
                }
                catch (ArgumentException) { gone = true; break; }
            }
            Check.True(gone, $"timed-out child {childPid} is still running");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_OPS_MODE", null);
            Environment.SetEnvironmentVariable("ZT_ISSUER_TEST_PID_FILE", null);
            if (childPid > 0)
            {
                try { using var stray = Process.GetProcessById(childPid); if (!stray.HasExited) stray.Kill(entireProcessTree: true); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
        }
        Check.True(!File.Exists(staging), "timed-out fake unexpectedly created staging");
        return;
    });
}
finally
{
    try { Directory.Delete(root, recursive: true); }
    catch { /* Best-effort cleanup of the isolated test root. */ }
}

Console.WriteLine($"RESULT passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;
