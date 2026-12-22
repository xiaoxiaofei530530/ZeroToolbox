using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZeroToolbox.Core;

public static class WireJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };
}

public sealed record ActivateRequest(string CardCode, string InstallId, string AppVersion);
public sealed record ActivateResponse(
    bool Ok, string? LicenseId, string? Token, string? ActivatedAt, string? ExpiresAt, string? ServerTime,
    bool Permanent = false);
public sealed record CheckRequest(string InstallId, string AppVersion);
public sealed record CheckResponse(
    bool Ok, bool Valid, string? LicenseId, string? ActivatedAt, string? ExpiresAt, string? ServerTime,
    bool Permanent = false);
public sealed record UpdateRequest(string InstallId, string CurrentVersion, string Platform);
public sealed record ApiError(string Code, string Message);
public sealed record ErrorEnvelope(bool Ok, ApiError? Error);

public sealed record LicenseInfo(
    string Id,
    string Status,
    string? ExpiresAt,
    string? ActivatedAt,
    string? LastCheckAt,
    bool Permanent = false);

public sealed record UpdateManifest(
    string Version,
    string Platform,
    string Url,
    string Sha256,
    long Size,
    string PublishedAt,
    string MinVersion,
    bool Mandatory,
    string KeyId);

public sealed record UpdateResponse(
    bool Ok,
    bool UpdateAvailable,
    bool Mandatory,
    string? MinVersion,
    UpdateManifest? Manifest,
    string? Signature);

public sealed record VerifiedUpdate(UpdateManifest Manifest, bool Mandatory);

public sealed class ApiException : Exception
{
    public string Code { get; }
    public int HttpStatus { get; }
    public ApiException(int httpStatus, string code, string message) : base(message)
    {
        HttpStatus = httpStatus;
        Code = code;
    }
}

public sealed class LicenseRejectedException : Exception
{
    public string Code { get; }
    public LicenseRejectedException(string code, string message) : base(message) { Code = code; }
}

public sealed class UpdateVerificationException : Exception
{
    public UpdateVerificationException(string message) : base(message) { }
}

public sealed class UpdateInstallException : Exception
{
    public bool RolledBack { get; }
    public UpdateInstallException(string message, bool rolledBack, Exception? inner = null) : base(message, inner)
    {
        RolledBack = rolledBack;
    }
}
