using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZeroToolbox.Core;

public sealed record LocalLicenseState(
    string InstallId,
    string? LicenseId,
    string? Status,
    string? ExpiresAt,
    string? ActivatedAt,
    string? LastVerifiedAt,
    bool Permanent = false);

public sealed class LocalStore
{
    public string DataRoot { get; }
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ZeroToolbox.DeviceToken.v1");
    private string StatePath => Path.Combine(DataRoot, "license-state.json");
    private string TokenPath => Path.Combine(DataRoot, "token.dpapi");

    public LocalStore(string dataRoot)
    {
        DataRoot = Path.GetFullPath(dataRoot);
        Directory.CreateDirectory(DataRoot);
    }

    public LocalLicenseState LoadOrCreate()
    {
        if (File.Exists(StatePath))
        {
            var existing = JsonSerializer.Deserialize<LocalLicenseState>(File.ReadAllText(StatePath), WireJson.Options);
            if (existing is not null && !string.IsNullOrWhiteSpace(existing.InstallId)) return existing;
        }
        var state = new LocalLicenseState(Guid.NewGuid().ToString("N"), null, null, null, null, null);
        SaveState(state);
        return state;
    }

    public void SaveState(LocalLicenseState state) => AtomicFiles.WriteJson(StatePath, state, WireJson.Indented);

    public void SaveToken(string token)
    {
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
        AtomicFiles.WriteBytes(TokenPath, encrypted);
    }

    public string? LoadToken()
    {
        if (!File.Exists(TokenPath)) return null;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException) { return null; }
    }

    public bool HasToken => LoadToken() is not null;

    public void ClearToken()
    {
        if (File.Exists(TokenPath)) File.Delete(TokenPath);
        var state = LoadOrCreate();
        SaveState(state with { Status = "signed_out" });
    }

    public void SaveActivation(string token, LicenseInfo license)
    {
        SaveToken(token);
        var s = LoadOrCreate();
        SaveState(s with
        {
            LicenseId = license.Id, Status = license.Status, ExpiresAt = license.ExpiresAt,
            ActivatedAt = license.ActivatedAt, LastVerifiedAt = DateTimeOffset.UtcNow.ToString("O"),
            Permanent = license.Permanent,
        });
    }

    public void SaveVerified(LicenseInfo license)
    {
        var s = LoadOrCreate();
        SaveState(s with
        {
            LicenseId = license.Id, Status = license.Status, ExpiresAt = license.ExpiresAt,
            LastVerifiedAt = DateTimeOffset.UtcNow.ToString("O"), Permanent = license.Permanent,
        });
    }
}

public static class AtomicFiles
{
    public static void WriteBytes(string path, ReadOnlySpan<byte> bytes)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }
            File.Move(temp, full, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void WriteJson<T>(string path, T value, JsonSerializerOptions options) =>
        WriteBytes(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, options)));
}
