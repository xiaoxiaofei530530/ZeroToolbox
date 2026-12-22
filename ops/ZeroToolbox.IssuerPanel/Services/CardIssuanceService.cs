using System.Globalization;
using System.IO;

namespace ZeroToolbox.IssuerPanel.Services;

public sealed record IssuedReceipt(int Count, int? DurationDays, string CsvPath, string FolderPath)
{
    public bool IsPermanent => DurationDays is null;
}

public enum IssuanceError
{
    None,
    InvalidRequest,
    OpsUnavailable,
    Unauthorized,
    Forbidden,
    RateLimited,
    ServerUnavailable,
    ConnectionFailed,
    TimedOut,
    InvalidResponse,
    ProcessFailed,
    OutputNotProduced,
    OutputConflictAfterIssue,
    OutputWriteFailedAfterIssue,
    Unexpected,
}

public sealed record IssuanceOutcome(bool Success, IssuedReceipt? Receipt, IssuanceError Error, string Message)
{
    public static IssuanceOutcome Ok(IssuedReceipt receipt) => new(true, receipt, IssuanceError.None, string.Empty);
    public static IssuanceOutcome Fail(IssuanceError error, string message) => new(false, null, error, message);
}

/// <summary>
/// Stages the plaintext in the destination directory, then atomically renames it without overwrite.
/// The panel never opens the generated CSV; bytes travel directly from Ops to the final file.
/// </summary>
public sealed class CardIssuanceService
{
    private readonly ICardIssuer _issuer;

    public CardIssuanceService(ICardIssuer issuer)
    {
        _issuer = issuer ?? throw new ArgumentNullException(nameof(issuer));
    }

    public async Task<IssuanceOutcome> IssueAsync(IssuerRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Re-check all file and path rules inside the workflow; UI validation alone is not a security boundary.
        var verified = IssuerValidator.Validate(request.Count.ToString(CultureInfo.InvariantCulture),
            request.DurationDays?.ToString(CultureInfo.InvariantCulture), request.CredentialPath, request.OutputPath,
            request.IsPermanent);
        if (!verified.IsValid) return IssuanceOutcome.Fail(IssuanceError.InvalidRequest, verified.Failure!.Message);
        var clean = verified.Request!;

        string? staging = null;
        try
        {
            staging = CreateStagingPath(clean.OutputPath);
            OpsGenerationResult generated;
            try
            {
                generated = await _issuer.GenerateAsync(
                    new OpsGenerationRequest(clean.Count, clean.DurationDays, clean.CredentialPath, staging), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OpsLaunchException ex)
            {
                return IssuanceOutcome.Fail(IssuanceError.OpsUnavailable, ex.Message);
            }
            catch (OperationCanceledException)
            {
                return TimeoutOutcome();
            }
            catch
            {
                return IssuanceOutcome.Fail(IssuanceError.Unexpected, "本次生成未完成，且未写出交付文件。请检查运行环境后重试。");
            }

            if (!generated.Success)
                return MapOpsFailure(generated.Failure);

            if (!File.Exists(staging) || new FileInfo(staging).Length <= 0)
            {
                return IssuanceOutcome.Fail(IssuanceError.OutputNotProduced,
                    "Ops 未写出可交付的明文文件，本次没有生成可用 CSV。请确认 Ops 版本后重试。");
            }

            try
            {
                // Both paths are in the same directory. Move without overwrite is the atomic publish step.
                if (File.Exists(clean.OutputPath) || Directory.Exists(clean.OutputPath))
                    throw new OutputConflictException();
                File.Move(staging, clean.OutputPath, overwrite: false);
                staging = null;
            }
            catch (OutputConflictException)
            {
                return IssuanceOutcome.Fail(IssuanceError.OutputConflictAfterIssue,
                    "保存位置刚刚被占用，拒绝覆盖；本次没有交付明文。正式 Worker 可能已生成卡密，请先核实再处理。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(clean.OutputPath) || Directory.Exists(clean.OutputPath))
                {
                    return IssuanceOutcome.Fail(IssuanceError.OutputConflictAfterIssue,
                        "保存位置刚刚被占用，拒绝覆盖；本次没有交付明文。正式 Worker 可能已生成卡密，请先核实再处理。");
                }
                return IssuanceOutcome.Fail(IssuanceError.OutputWriteFailedAfterIssue,
                    "正式 Worker 已返回，但未能写入目标 CSV；本次没有交付明文。请检查目录权限并先核实后台卡密。");
            }

            return IssuanceOutcome.Ok(new IssuedReceipt(clean.Count, clean.DurationDays, clean.OutputPath,
                Path.GetDirectoryName(clean.OutputPath)!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return IssuanceOutcome.Fail(IssuanceError.InvalidRequest, "无法准备本次保存位置，请检查目录是否存在及是否可写。");
        }
        finally
        {
            if (staging is not null)
            {
                try
                {
                    if (File.Exists(staging)) File.Delete(staging);
                }
                catch
                {
                    // Best-effort cleanup of our own temporary file only. Never delete the user's target.
                }
            }
        }
    }

    private static string CreateStagingPath(string destination)
    {
        var folder = Path.GetDirectoryName(destination)!;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var candidate = Path.Combine(folder, ".zerotoolbox-" + Guid.NewGuid().ToString("N") + ".pending");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new IOException("Unable to allocate a staging path.");
    }

    private static IssuanceOutcome MapOpsFailure(OpsFailureKind failure) => failure switch
    {
        OpsFailureKind.Unauthorized => IssuanceOutcome.Fail(IssuanceError.Unauthorized,
            "管理员凭据未通过正式 Worker 的认证，请检查所选凭据文件。"),
        OpsFailureKind.Forbidden => IssuanceOutcome.Fail(IssuanceError.Forbidden,
            "当前管理员凭据没有生成卡密的权限。"),
        OpsFailureKind.RateLimited => IssuanceOutcome.Fail(IssuanceError.RateLimited,
            "正式 Worker 当前请求较多，请稍后再试。"),
        OpsFailureKind.ServerUnavailable => IssuanceOutcome.Fail(IssuanceError.ServerUnavailable,
            "正式 Worker 暂时不可用，请稍后再试。"),
        OpsFailureKind.ConnectionFailed => IssuanceOutcome.Fail(IssuanceError.ConnectionFailed,
            "未能连接固定正式 Worker，请检查网络后重试。"),
        OpsFailureKind.TimedOut => TimeoutOutcome(),
        OpsFailureKind.LaunchFailed => IssuanceOutcome.Fail(IssuanceError.OpsUnavailable,
            "未找到可用的现有 Ops 或 .NET 运行时，请先构建或部署完整面板。"),
        OpsFailureKind.InvalidResponse => IssuanceOutcome.Fail(IssuanceError.InvalidResponse,
            "Ops 返回了无法确认的结果，本次未写出 CSV；卡密可能已生成，请先核实后再重试。"),
        _ => IssuanceOutcome.Fail(IssuanceError.ProcessFailed,
            "现有 Ops 未能完成本次生成，本次未写出 CSV。若无法确认结果，请先核实后再重试。"),
    };

    private static IssuanceOutcome TimeoutOutcome() => IssuanceOutcome.Fail(IssuanceError.TimedOut,
        "调用现有 Ops 超时，生成结果未知；本次没有写出 CSV，请先核实后再决定是否重试。");

    private sealed class OutputConflictException : IOException { }
}
