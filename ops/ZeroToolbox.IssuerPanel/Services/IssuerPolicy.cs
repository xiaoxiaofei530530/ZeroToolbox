using System.Globalization;
using System.IO;

namespace ZeroToolbox.IssuerPanel.Services;

/// <summary>The single production endpoint and the limits accepted by the existing Ops/Worker.</summary>
public static class IssuerPolicy
{
    public const string WorkerBaseUrl = "https://zero-toolbox-auth.xiaoxiaofei530.workers.dev";
    public const string WorkerHost = "zero-toolbox-auth.xiaoxiaofei530.workers.dev";
    public const int MinCardCount = 1;
    public const int MaxCardCount = 500;
    public const int MinDurationDays = 1;
    public const int MaxDurationDays = 36500;
    public static readonly IReadOnlyList<int> PresetDurations = new[] { 7, 30, 90, 365 };
}

public enum IssuerField
{
    CredentialPath,
    Count,
    DurationDays,
    OutputPath,
}

public sealed record IssuerRequest(int Count, int? DurationDays, string CredentialPath, string OutputPath)
{
    public bool IsPermanent => DurationDays is null;
}

public sealed record ValidationFailure(IssuerField Field, string Message);

public sealed record ValidationResult(IssuerRequest? Request, ValidationFailure? Failure)
{
    public bool IsValid => Request is not null && Failure is null;
}

public static class IssuerValidator
{
    public static ValidationResult Validate(
        string? countText,
        string? durationText,
        string? credentialPath,
        string? outputPath,
        bool permanent = false)
    {
        var credentialFailure = ValidateCredentialPath(credentialPath, out var normalizedCredential);
        if (credentialFailure is not null) return new(null, credentialFailure);

        if (!int.TryParse((countText ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count < IssuerPolicy.MinCardCount || count > IssuerPolicy.MaxCardCount)
        {
            return new(null, new(IssuerField.Count,
                $"发卡数量必须是 {IssuerPolicy.MinCardCount}–{IssuerPolicy.MaxCardCount} 的整数。"));
        }

        int? days = null;
        if (!permanent)
        {
            if (!int.TryParse((durationText ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedDays)
                || parsedDays < IssuerPolicy.MinDurationDays || parsedDays > IssuerPolicy.MaxDurationDays)
            {
                return new(null, new(IssuerField.DurationDays,
                    $"自定义有效期必须是 {IssuerPolicy.MinDurationDays}–{IssuerPolicy.MaxDurationDays} 的整数天。"));
            }
            days = parsedDays;
        }

        var outputFailure = ValidateOutputPath(outputPath, normalizedCredential, out var normalizedOutput);
        if (outputFailure is not null) return new(null, outputFailure);

        return new(new IssuerRequest(count, days, normalizedCredential, normalizedOutput), null);
    }

    private static ValidationFailure? ValidateCredentialPath(string? input, out string normalized)
    {
        normalized = string.Empty;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return new(IssuerField.CredentialPath, "请选择管理员凭据文件。");
        if (!Path.IsPathFullyQualified(text)) return new(IssuerField.CredentialPath, "管理员凭据文件路径必须是完整路径。");

        try
        {
            normalized = Path.GetFullPath(text);
            // Deliberately checks existence only. The panel never opens or reads this file.
            if (!File.Exists(normalized)) return new(IssuerField.CredentialPath, "管理员凭据文件不存在，请重新选择。");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return new(IssuerField.CredentialPath, "无法访问管理员凭据文件路径，请重新选择。");
        }

        return null;
    }

    private static ValidationFailure? ValidateOutputPath(string? input, string credentialPath, out string normalized)
    {
        normalized = string.Empty;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return new(IssuerField.OutputPath, "请选择本次 CSV 的保存位置。");
        if (!Path.IsPathFullyQualified(text)) return new(IssuerField.OutputPath, "保存路径必须是完整路径。");

        try
        {
            if (!string.Equals(Path.GetExtension(text), ".csv", StringComparison.OrdinalIgnoreCase))
                return new(IssuerField.OutputPath, "保存文件必须使用 .csv 扩展名。");

            normalized = Path.GetFullPath(text);
            var fileName = Path.GetFileName(normalized);
            if (fileName.Length == 0 || fileName is "." or ".." || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return new(IssuerField.OutputPath, "CSV 文件名无效，请重新选择保存位置。");

            var folder = Path.GetDirectoryName(normalized);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return new(IssuerField.OutputPath, "保存目录不存在，请先创建该文件夹。");

            if (string.Equals(normalized, credentialPath, StringComparison.OrdinalIgnoreCase))
                return new(IssuerField.OutputPath, "CSV 保存路径不能与管理员凭据文件相同。");

            if (File.Exists(normalized) || Directory.Exists(normalized))
                return new(IssuerField.OutputPath, "目标 CSV 已存在，拒绝覆盖。请更换文件名或保存位置。");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return new(IssuerField.OutputPath, "保存路径无效或无法访问，请重新选择。");
        }

        return null;
    }
}
