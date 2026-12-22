using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.Ops;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var a = Parse(args);
        var command = args.FirstOrDefault(x => !x.StartsWith("--")) ?? "";
        try
        {
            switch (command)
            {
                case "keygen": KeyGen(a); break;
                case "hash": HashFile(a); break;
                case "sign-manifest": SignManifest(a); break;
                case "verify-envelope": VerifyEnvelope(a); break;
                case "register": await AdminPost(a, "api/admin/releases/register", await File.ReadAllTextAsync(Required(a, "envelope"))); break;
                case "generate-cards": await GenerateCards(a); break;
                case "list-licenses": await AdminGet(a, "api/admin/licenses?limit=" + Uri.EscapeDataString(a.GetValueOrDefault("limit") ?? "100")); break;
                case "unbind":
                    await AdminPost(a, "api/admin/unbind", JsonSerializer.Serialize(new
                    {
                        license_id = Required(a, "license-id"),
                        install_id = a.GetValueOrDefault("install-id"),
                    }, WireJson.Options)); break;
                case "revoke":
                    await AdminPost(a, "api/admin/revoke", JsonSerializer.Serialize(new { license_id = Required(a, "license-id") }, WireJson.Options)); break;
                case "withdraw":
                    await AdminPost(a, "api/admin/releases/withdraw", JsonSerializer.Serialize(new
                    {
                        version = Required(a, "version"), platform = a.GetValueOrDefault("platform") ?? "win-x64",
                    }, WireJson.Options)); break;
                default:
                    Console.Error.WriteLine("Commands: keygen | hash | sign-manifest | verify-envelope | register | generate-cards | list-licenses | unbind | revoke | withdraw");
                    return 2;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }

    private static void KeyGen(Dictionary<string, string?> a)
    {
        var dir = Path.GetFullPath(Required(a, "out-dir"));
        var privatePath = Path.Combine(dir, "release-signing-private.pem");
        var publicPath = Path.Combine(dir, "release-signing-public.b64");
        if (File.Exists(privatePath) || File.Exists(publicPath))
            throw new IOException("密钥文件已存在；拒绝静默覆盖签名私钥。");
        Directory.CreateDirectory(dir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();
        var publicSpki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        File.WriteAllText(privatePath, pem + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(publicPath, publicSpki, new UTF8Encoding(false));
        // Best-effort NTFS owner-only ACL on the private key directory.
        try
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            System.IO.FileSystemAclExtensions.SetAccessControl(new DirectoryInfo(dir), security);
        }
        catch { /* key material is already confined to the ignored local secrets directory */ }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, key_id = UpdateSignature.KeyIdFromPublicSpki(publicSpki),
            private_key = privatePath, public_key_file = publicPath, public_key_spki_b64 = publicSpki,
        }, WireJson.Indented));
    }

    private static void HashFile(Dictionary<string, string?> a)
    {
        var path = Path.GetFullPath(Required(a, "file"));
        using var fs = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(fs));
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, file = path, size = new FileInfo(path).Length, sha256 = hash }, WireJson.Options));
    }

    private static void SignManifest(Dictionary<string, string?> a)
    {
        var privatePem = File.ReadAllText(Required(a, "private-key"));
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        if (key.KeySize != 256) throw new InvalidOperationException("签名密钥必须是 ECDSA P-256。");
        var publicSpki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var version = Required(a, "version");
        var minVersion = Required(a, "min-version");
        if (!SemVer.TryParse(version, out var target) || !SemVer.TryParse(minVersion, out var minimum) ||
            !RegexPlainSemver(version) || !RegexPlainSemver(minVersion))
            throw new ArgumentException("version/min-version 必须是 major.minor.patch 纯数字格式。");
        var published = a.GetValueOrDefault("published-at") ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        if (!DateTimeOffset.TryParse(published, out var dt) || dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ") != published)
            throw new ArgumentException("published-at 必须是规范 UTC ISO-8601（毫秒三位、Z）。");
        var sha = Required(a, "sha256").ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(sha, "^[0-9a-f]{64}$")) throw new ArgumentException("sha256 必须为64位小写十六进制。");
        if (!long.TryParse(a.GetValueOrDefault("size"), out var size) || size <= 0) throw new ArgumentException("size 非法。");
        var mandatoryText = a.GetValueOrDefault("mandatory") ?? "false";
        if (mandatoryText is not ("true" or "false")) throw new ArgumentException("mandatory 必须是 true 或 false。");
        var manifest = new UpdateManifest(version, a.GetValueOrDefault("platform") ?? "win-x64", Required(a, "url"),
            sha, size, published, minVersion, mandatoryText == "true", UpdateSignature.KeyIdFromPublicSpki(publicSpki));
        var canonical = Encoding.UTF8.GetBytes(UpdateSignature.CanonicalManifest(manifest));
        var sig = key.SignData(canonical, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (sig.Length != 64) throw new CryptographicException("ECDSA 签名长度不是64字节。");
        var envelope = new Envelope(manifest, Convert.ToBase64String(sig));
        var output = Path.GetFullPath(Required(a, "out"));
        AtomicFiles.WriteJson(output, envelope, WireJson.Indented);
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, key_id = manifest.KeyId, version, envelope = output }, WireJson.Options));
    }

    private static bool RegexPlainSemver(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$");

    private static void VerifyEnvelope(Dictionary<string, string?> a)
    {
        var path = Path.GetFullPath(Required(a, "envelope"));
        var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path), WireJson.Options)
            ?? throw new InvalidDataException("envelope 无法解析。");
        var publicSpki = File.ReadAllText(Required(a, "public-key")).Trim();
        var response = new UpdateResponse(true, true, envelope.Manifest.Mandatory, envelope.Manifest.MinVersion, envelope.Manifest, envelope.Signature);
        // Verification helper also needs a current version; use the lowest possible for structural/signature checks.
        var verified = UpdateSignature.Verify(response, "0.0.0", publicSpki, "https://github.com/");
        Console.WriteLine(JsonSerializer.Serialize(new { ok = verified is not null, key_id = envelope.Manifest.KeyId, version = envelope.Manifest.Version }, WireJson.Options));
    }

    private static async Task GenerateCards(Dictionary<string, string?> a)
    {
        var count = int.Parse(a.GetValueOrDefault("count") ?? "1");
        var permanentFlag = a.TryGetValue("permanent", out var permanentValue);
        if (permanentFlag && permanentValue is not ("true" or "false"))
            throw new ArgumentException("--permanent 不接受其他值；请单独使用 --permanent。");
        var permanent = permanentFlag && permanentValue == "true";
        if (permanent && a.ContainsKey("duration-days"))
            throw new ArgumentException("永久卡密不能同时指定 --duration-days。");
        int? days = null;
        if (!permanent)
            days = int.Parse(a.GetValueOrDefault("duration-days") ?? throw new ArgumentException("需要 --duration-days，或使用 --permanent。"));
        var requestBody = permanent
            ? JsonSerializer.Serialize(new { count, permanent = true }, WireJson.Options)
            : JsonSerializer.Serialize(new { count, duration_days = days!.Value }, WireJson.Options);
        var response = await AdminPostRaw(a, "api/admin/cards", requestBody);
        using var doc = JsonDocument.Parse(response);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True
            || !root.TryGetProperty("cards", out var cardsElement) || cardsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("发卡响应缺少成功标志或卡密列表。");
        if (permanent)
        {
            if (!root.TryGetProperty("permanent", out var rootPermanent) || rootPermanent.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("duration_seconds", out var rootDuration) || rootDuration.ValueKind != JsonValueKind.Null)
                throw new InvalidDataException("永久发卡响应与请求不一致；未写出交付文件。");
        }
        else if (root.TryGetProperty("permanent", out var rootPermanent) && rootPermanent.ValueKind != JsonValueKind.False)
        {
            throw new InvalidDataException("有限期发卡响应被标记为永久；未写出交付文件。");
        }
        var actualCount = cardsElement.GetArrayLength();
        if (actualCount != count) throw new InvalidDataException("发卡响应张数与请求不一致；未写出交付文件。");

        var outPath = Path.GetFullPath(Required(a, "out"));
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var sb = new StringBuilder("id,card_code,duration_seconds\n");
        var written = 0;
        foreach (var c in cardsElement.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object
                || !c.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String
                || !c.TryGetProperty("code", out var codeElement) || codeElement.ValueKind != JsonValueKind.String
                || !c.TryGetProperty("permanent", out var cardPermanent)
                || !c.TryGetProperty("duration_seconds", out var cardDuration))
                throw new InvalidDataException("发卡响应中的卡密条目格式无效；未写出交付文件。");
            var id = idElement.GetString();
            var code = codeElement.GetString();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(code)
                || id.IndexOfAny(new[] { ',', '\r', '\n' }) >= 0 || code.IndexOfAny(new[] { ',', '\r', '\n' }) >= 0)
                throw new InvalidDataException("发卡响应中的卡密条目含有无效字符；未写出交付文件。");
            if (permanent)
            {
                if (cardPermanent.ValueKind != JsonValueKind.True || cardDuration.ValueKind != JsonValueKind.Null)
                    throw new InvalidDataException("卡密有效期与永久请求不一致；未写出交付文件。");
                sb.Append(id).Append(',').Append(code).Append(",永久\n");
            }
            else
            {
                if (cardPermanent.ValueKind != JsonValueKind.False
                    || cardDuration.ValueKind != JsonValueKind.Number || !cardDuration.TryGetInt64(out var seconds)
                    || seconds <= 0)
                    throw new InvalidDataException("卡密有效期与有限期请求不一致；未写出交付文件。");
                sb.Append(id).Append(',').Append(code).Append(',').Append(seconds).Append('\n');
            }
            written++;
        }
        // Plaintext codes are returned by the server exactly once. This is the one-time handoff file.
        File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
        const string warning = "卡密明文仅保存在此交付文件；请立即转入安全发放渠道，勿提交到 Git。";
        Console.WriteLine(permanent
            ? JsonSerializer.Serialize(new { ok = true, count = written, duration_seconds = (long?)null, permanent = true, validity = "permanent", plaintext_file = outPath, warning }, WireJson.Options)
            : JsonSerializer.Serialize(new { ok = true, count = written, duration_days = days!.Value, plaintext_file = outPath, warning }, WireJson.Options));
    }

    private static async Task AdminGet(Dictionary<string, string?> a, string path)
    {
        using var http = NewAdminClient(a, out _);
        using var res = await http.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}: {text}");
        Console.WriteLine(text);
    }

    private static async Task AdminPost(Dictionary<string, string?> a, string path, string body)
    {
        var text = await AdminPostRaw(a, path, body);
        Console.WriteLine(text);
    }

    private static async Task<string> AdminPostRaw(Dictionary<string, string?> a, string path, string body)
    {
        using var http = NewAdminClient(a, out _);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await http.PostAsync(path, content);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}: {text}");
        return text;
    }

    private static HttpClient NewAdminClient(Dictionary<string, string?> a, out string token)
    {
        var baseUrl = Required(a, "api").TrimEnd('/') + "/";
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
            throw new ArgumentException("管理 API 必须使用 HTTPS（本机回环测试可用 HTTP）。");
        token = File.ReadAllText(Required(a, "admin-token-file")).Trim();
        if (token.Length == 0) throw new ArgumentException("管理令牌文件为空。");
        var http = new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZeroToolbox-Ops/1.0");
        return http;
    }

    private static string Required(Dictionary<string, string?> a, string key) =>
        a.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("缺少参数 --" + key);

    private static Dictionary<string, string?> Parse(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            var key = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) result[key] = args[++i];
            else result[key] = "true";
        }
        return result;
    }

    private sealed record Envelope(UpdateManifest Manifest, string Signature);
}
