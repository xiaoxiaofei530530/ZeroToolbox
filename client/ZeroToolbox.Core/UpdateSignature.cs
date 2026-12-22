using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ZeroToolbox.Core;

public static class UpdateSignature
{
    public const string Platform = "win-x64";
    private static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    public static string KeyIdFromPublicSpki(string base64Spki)
    {
        var der = Convert.FromBase64String(base64Spki);
        return Convert.ToHexStringLower(SHA256.HashData(der))[..16];
    }

    public static string CanonicalManifest(UpdateManifest m)
    {
        // Domain-separated, line-oriented canonical bytes shared verbatim with the Worker and signer.
        return string.Join("\n",
            "ZT-MANIFEST-V1", m.Version, m.Platform, m.Url, m.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
            m.Sha256, m.MinVersion, m.Mandatory ? "true" : "false", m.PublishedAt, m.KeyId);
    }

    public static VerifiedUpdate? Verify(
        UpdateResponse response, string currentVersion, string pinnedPublicKeySpkiBase64,
        string? allowedReleasePrefix = null)
    {
        if (!response.Ok) throw new UpdateVerificationException("更新接口未返回 ok。");
        if (!response.UpdateAvailable) return null;
        var m = response.Manifest ?? throw new UpdateVerificationException("更新清单缺失。");
        if (string.IsNullOrWhiteSpace(response.Signature)) throw new UpdateVerificationException("更新签名缺失。");
        if (!SemVer.TryParse(currentVersion, out var current)) throw new UpdateVerificationException("本机版本号非法。");
        if (!SemVer.TryParse(m.Version, out var target)) throw new UpdateVerificationException("更新版本号非法。");
        if (!SemVer.TryParse(m.MinVersion, out var minimum)) throw new UpdateVerificationException("最低版本号非法。");
        if (target.CompareTo(current) <= 0) throw new UpdateVerificationException("更新版本不高于当前版本。");
        if (minimum.CompareTo(target) > 0) throw new UpdateVerificationException("最低版本高于目标版本。");
        if (m.Platform != Platform) throw new UpdateVerificationException("更新平台不匹配。");
        var prefix = allowedReleasePrefix ?? BuildConfig.ReleaseUrlPrefix;
        if (!Uri.TryCreate(m.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !m.Url.StartsWith(prefix, StringComparison.Ordinal) || m.Url.Contains('?') || m.Url.Contains('#'))
            throw new UpdateVerificationException("更新下载地址不在固定白名单前缀内。");
        if (m.Size <= 0 || m.Size > 512L * 1024 * 1024) throw new UpdateVerificationException("更新包大小非法。");
        if (!Sha256Pattern.IsMatch(m.Sha256)) throw new UpdateVerificationException("更新 SHA-256 格式非法。");
        if (!DateTimeOffset.TryParse(m.PublishedAt, out _)) throw new UpdateVerificationException("发布时间非法。");
        var fields = new[] { m.Version, m.Platform, m.Url, m.Sha256, m.MinVersion, m.PublishedAt, m.KeyId };
        if (fields.Any(f => f.Length == 0 || f.Contains('\n') || f.Contains('\r')))
            throw new UpdateVerificationException("更新清单字段包含非法换行。");

        byte[] der, signature;
        try
        {
            der = Convert.FromBase64String(pinnedPublicKeySpkiBase64);
            signature = Convert.FromBase64String(response.Signature);
        }
        catch (FormatException) { throw new UpdateVerificationException("公钥或签名不是合法 Base64。"); }
        var expectedId = Convert.ToHexStringLower(SHA256.HashData(der))[..16];
        if (m.KeyId != expectedId) throw new UpdateVerificationException("更新 key_id 与客户端固定公钥不匹配。");

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(der, out var read);
        if (read != der.Length) throw new UpdateVerificationException("固定公钥格式非法。");
        var signedBytes = Encoding.UTF8.GetBytes(CanonicalManifest(m));
        bool valid;
        try
        {
            valid = ecdsa.VerifyData(signedBytes, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException) { valid = false; }
        if (!valid) throw new UpdateVerificationException("更新清单 ECDSA 签名校验失败。");
        return new VerifiedUpdate(m, m.Mandatory || current.CompareTo(minimum) < 0);
    }
}
