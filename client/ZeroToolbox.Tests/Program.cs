using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.Tests;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly string WorkRoot = Path.Combine(Path.GetTempPath(), "ZeroToolbox-tests-" + Guid.NewGuid().ToString("N"));
    private const string Prefix = "https://github.com/acme/ZeroToolbox/releases/download/";
    private const string ReleaseUrl = Prefix + "v1.1.0/ZeroToolbox-win-x64.zip";

    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "fail-selftest.flag")))
            {
                Console.WriteLine("SELF_TEST_FAIL injected fixture failure");
                return 1;
            }
            Console.WriteLine("SELF_TEST_OK fixture");
            return 0;
        }
        Directory.CreateDirectory(WorkRoot);
        try
        {
            TestSemVer();
            TestSignatures();
            TestLocalStore();
            TestSingleFileBootstrap();
            await TestLicenseServiceAsync();
            await TestDownloaderAsync();
            await TestInstallerAndRecoveryAsync();
            Console.WriteLine($"RESULT passed={_passed} failed={_failed}");
            return _failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("UNHANDLED " + ex);
            return 2;
        }
        finally { try { Directory.Delete(WorkRoot, true); } catch { } }
    }

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine("PASS " + name); }
        else { _failed++; Console.WriteLine("FAIL " + name); }
    }

    private static void Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); Check(false, name); }
        catch (T) { Check(true, name); }
        catch (Exception ex) { Check(false, name + " (wrong exception " + ex.GetType().Name + ")"); }
    }

    private static async Task ThrowsAsync<T>(Func<Task> action, string name) where T : Exception
    {
        try { await action(); Check(false, name); }
        catch (T) { Check(true, name); }
        catch (Exception ex) { Check(false, name + " (wrong exception " + ex.GetType().Name + ")"); }
    }

    private static void TestSemVer()
    {
        Check(SemVer.Parse("1.10.0").CompareTo(SemVer.Parse("1.2.9")) > 0, "semver numeric minor ordering");
        Check(SemVer.Parse("2.0.0").CompareTo(SemVer.Parse("2.0.0-rc.1")) > 0, "semver stable above prerelease");
        Check(SemVer.Parse("1.0.0-alpha.2").CompareTo(SemVer.Parse("1.0.0-alpha.10")) < 0, "semver numeric prerelease ordering");
        Check(!SemVer.TryParse("1.2", out _) && !SemVer.TryParse("../1.2.3", out _), "semver rejects malformed/traversal");
    }

    private static void TestSignatures()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var kid = UpdateSignature.KeyIdFromPublicSpki(pub);
        var json = JsonDocument.Parse("{\"version\":\"1.1.0\",\"platform\":\"win-x64\",\"url\":\"" + ReleaseUrl +
            "\",\"size\":123,\"sha256\":\"" + new string('a', 64) + "\",\"min_version\":\"1.0.0\",\"mandatory\":false,\"published_at\":\"2026-12-22T10:00:00.000Z\",\"key_id\":\"" + kid + "\"}");
        var m = json.RootElement.Deserialize<UpdateManifest>(WireJson.Options)!;
        var sig = Sign(m, key);
        UpdateResponse R(UpdateManifest x, string s) => new(true, true, x.Mandatory, x.MinVersion, x, s);
        var verified = UpdateSignature.Verify(R(m, sig), "1.0.0", pub, Prefix);
        Check(verified is not null && !verified.Mandatory && verified.Manifest.Version == "1.1.0", "ECDSA P-256 signed manifest accepted, optional");
        Check(UpdateSignature.Verify(R(m, sig), "0.9.0", pub, Prefix)!.Mandatory, "current below signed min_version is mandatory");
        var forced = m with { Mandatory = true };
        Check(UpdateSignature.Verify(R(forced, Sign(forced, key)), "1.0.0", pub, Prefix)!.Mandatory, "signed mandatory flag is enforced");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m with { Url = ReleaseUrl + "-tampered" }, sig), "1.0.0", pub, Prefix), "tampered URL rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m with { Size = 124 }, sig), "1.0.0", pub, Prefix), "tampered size rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m, sig), "1.1.0", pub, Prefix), "non-newer candidate rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m, sig), "1.0.0", pub, "https://github.com/evil/releases/download/"), "unapproved URL prefix rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m with { KeyId = new string('0', 16) }, sig), "1.0.0", pub, Prefix), "wrong key_id rejected");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = Convert.FromBase64String(sig); bytes[7] ^= 1;
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m, Convert.ToBase64String(bytes)), "1.0.0", pub, Prefix), "bit-flipped signature rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m, Sign(m, other)), "1.0.0", pub, Prefix), "signature by another key rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m, "not-base64!!"), "1.0.0", pub, Prefix), "malformed signature rejected");
        Throws<UpdateVerificationException>(() => UpdateSignature.Verify(R(m with { Version = "1.1.0\nforged" }, sig), "1.0.0", pub, Prefix), "manifest newline injection rejected");
        var none = new UpdateResponse(true, false, false, null, null, null);
        Check(UpdateSignature.Verify(none, "1.0.0", pub, Prefix) is null, "no update needs no signature");
        Check(UpdateSignature.KeyIdFromPublicSpki(BuildConfig.PinnedUpdatePublicKeySpkiBase64) == "1bf4db9489efe840", "client embeds expected release public key id");
    }

    private static string Sign(UpdateManifest manifest, ECDsa key) => Convert.ToBase64String(
        key.SignData(Encoding.UTF8.GetBytes(UpdateSignature.CanonicalManifest(manifest)), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private static void TestLocalStore()
    {
        var dir = Path.Combine(WorkRoot, "store");
        var store = new LocalStore(dir);
        var s1 = store.LoadOrCreate();
        var s2 = store.LoadOrCreate();
        Check(s1.InstallId == s2.InstallId && System.Text.RegularExpressions.Regex.IsMatch(s1.InstallId, "^[a-f0-9]{32}$"), "installation id is stable and valid");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        store.SaveActivation(token, new LicenseInfo("license-id", "active", DateTimeOffset.UtcNow.AddDays(1).ToString("O"), DateTimeOffset.UtcNow.ToString("O"), null));
        var encrypted = File.ReadAllBytes(Path.Combine(dir, "token.dpapi"));
        Check(!encrypted.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(token)), "token file is not plaintext");
        Check(IndexOf(encrypted, Encoding.UTF8.GetBytes(token)) < 0, "plaintext token bytes absent from DPAPI file");
        Check(store.LoadToken() == token, "DPAPI roundtrip under current Windows user");
        var state = File.ReadAllText(Path.Combine(dir, "license-state.json"));
        Check(!state.Contains(token, StringComparison.Ordinal), "metadata state does not contain device token");
        store.ClearToken();
        Check(!store.HasToken && !File.Exists(Path.Combine(dir, "token.dpapi")), "clearing credential removes DPAPI file");
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    private sealed class StubHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body), RequestMessage = request };
            return Task.FromResult(response);
        }
    }

    private static async Task TestDownloaderAsync()
    {
        var dir = Path.Combine(WorkRoot, "downloads"); Directory.CreateDirectory(dir);
        var body = RandomNumberGenerator.GetBytes(180_321);
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));
        var uri = new Uri("https://github.com/acme/ZeroToolbox/releases/download/v1.1.0/ZeroToolbox-win-x64.zip");
        var ok = Path.Combine(dir, "ok.zip");
        using (var http = new HttpClient(new StubHandler(body)))
        {
            var progress = new CaptureProgress();
            await UpdateDownloader.DownloadWithClientAsync(http, uri, body.Length, sha, ok, progress);
            Check(File.ReadAllBytes(ok).AsSpan().SequenceEqual(body) && progress.Last == body.Length, "streaming download size/SHA-256 accepted and progress reported");
            var bad = Path.Combine(dir, "bad.zip");
            await ThrowsAsync<UpdateInstallException>(() => UpdateDownloader.DownloadWithClientAsync(http, uri, body.Length, new string('0', 64), bad), "download hash mismatch rejected");
            Check(!File.Exists(bad), "hash-mismatched partial download deleted");
            var truncated = Path.Combine(dir, "truncated.zip");
            await ThrowsAsync<UpdateInstallException>(() => UpdateDownloader.DownloadWithClientAsync(http, uri, body.Length + 1, sha, truncated), "download size mismatch rejected");
            Check(!File.Exists(truncated), "size-mismatched partial download deleted");
            var plain = Path.Combine(dir, "plain.zip");
            await ThrowsAsync<UpdateVerificationException>(() => UpdateDownloader.DownloadWithClientAsync(http, new Uri("http://github.com/a.zip"), body.Length, sha, plain), "non-HTTPS download rejected");
        }
    }

    private sealed class CaptureProgress : IProgress<long>
    {
        public long Last;
        public void Report(long value) => Last = value;
    }

    private static string MakeCandidateZip(string name, bool failSelfTest)
    {
        var zipPath = Path.Combine(WorkRoot, name);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var baseName = Path.GetFileName(file);
            if (baseName.Equals(Path.GetFileName(zipPath), StringComparison.OrdinalIgnoreCase)) continue;
            if (!(baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                  baseName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                  baseName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))) continue;
            zip.CreateEntryFromFile(file, baseName);
        }
        if (failSelfTest)
        {
            var marker = zip.CreateEntry("fail-selftest.flag");
            using var writer = new StreamWriter(marker.Open());
            writer.Write("fail");
        }
        return zipPath;
    }

    private static UpdateManifest ManifestFor(string zipPath, string version) => new(
        version, "win-x64", ReleaseUrl, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zipPath))),
        new FileInfo(zipPath).Length, DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), "1.0.0", false, "1bf4db9489efe840");

    private static async Task TestInstallerAndRecoveryAsync()
    {
        var layout = new InstallLayout(Path.Combine(WorkRoot, "install"));
        layout.EnsureDirectories();
        Directory.CreateDirectory(layout.VersionDir("1.0.0"));
        layout.WriteCurrent(new CurrentPointer("1.0.0", "", Path.Combine("versions", "1.0.0")));
        layout.WriteHealthy(new HealthyPointer("1.0.0", DateTimeOffset.UtcNow.ToString("O")));

        var goodZip = MakeCandidateZip("candidate-good.zip", false);
        var goodManifest = ManifestFor(goodZip, "1.1.0");
        var good = await UpdateInstaller.ApplyAsync(layout, new VerifiedUpdate(goodManifest, false), goodZip);
        Check(good.Version == "1.1.0" && good.RestartRequired && layout.ReadCurrent()?.Version == "1.1.0", "self-test-passing candidate switches current pointer");
        Check(layout.ReadPending() is null && File.Exists(layout.AppExe("1.1.0")) && File.Exists(layout.HealthyPath), "successful transaction commits and installs target executable");
        Check(File.ReadAllText(Path.Combine(layout.LogsDir, "install.log")).Contains("update_install_committed"), "successful install audited");

        // Simulate power/process loss after current.json switched but before pending.json was deleted.
        layout.WritePending(new PendingTransaction("crash-after-switch", "1.0.0", "1.1.0", "", DateTimeOffset.UtcNow.ToString("O")));
        Check(RecoveryService.RecoverPending(layout) && layout.ReadCurrent()?.Version == "1.0.0" && layout.ReadPending() is null, "interrupted transaction after switch rolls back to previous version");
        Check(layout.ReadCurrent()?.Previous == "", "rollback restores previous pointer rather than pointing a version at itself");
        Check(JsonSerializer.Deserialize<HealthyPointer>(File.ReadAllText(layout.HealthyPath), WireJson.Options)?.Version == "1.0.0", "rollback restores healthy pointer");
        Check(!RecoveryService.RecoverPending(layout) && layout.ReadCurrent()?.Version == "1.0.0", "recovery is idempotent");
        Check(File.ReadAllText(Path.Combine(layout.LogsDir, "install.log")).Contains("update_rolled_back"), "rollback audited");

        // A crash before the pointer switch must discard only the intent marker.
        layout.WritePending(new PendingTransaction("crash-before-switch", "1.0.0", "1.1.0", "", DateTimeOffset.UtcNow.ToString("O")));
        Check(!RecoveryService.RecoverPending(layout) && layout.ReadCurrent()?.Version == "1.0.0" && layout.ReadPending() is null, "interrupted transaction before switch keeps old version and clears marker");

        var badZip = MakeCandidateZip("candidate-bad.zip", true);
        var badManifest = ManifestFor(badZip, "1.1.0");
        UpdateInstallException? badError = null;
        try { await UpdateInstaller.ApplyAsync(layout, new VerifiedUpdate(badManifest, false), badZip); }
        catch (UpdateInstallException ex) { badError = ex; }
        Check(badError is { RolledBack: true } && layout.ReadCurrent()?.Version == "1.0.0" && layout.ReadPending() is null, "failed candidate self-test rolls back and leaves old version active");
        Check(!Directory.Exists(layout.VersionDir("1.1.0")), "failed candidate directory removed");
        Check(File.ReadAllText(Path.Combine(layout.LogsDir, "install.log")).Contains("stage=self_test"), "self-test rollback audited");

        var evilZip = Path.Combine(WorkRoot, "candidate-zip-slip.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("../escape.txt");
            using (var w = new StreamWriter(e.Open())) w.Write("escape");
            var e2 = z.CreateEntry("ZeroToolbox.exe");
            using (var w2 = new StreamWriter(e2.Open())) w2.Write("not an executable");
        }
        var evilManifest = ManifestFor(evilZip, "1.2.0");
        await ThrowsAsync<UpdateInstallException>(() => UpdateInstaller.ApplyAsync(layout, new VerifiedUpdate(evilManifest, false), evilZip), "zip-slip archive rejected");
        Check(layout.ReadCurrent()?.Version == "1.0.0" && !File.Exists(Path.Combine(layout.VersionsDir, "escape.txt")) && !File.Exists(Path.Combine(WorkRoot, "escape.txt")), "path traversal writes nothing and leaves current unchanged");

        var brokenZip = Path.Combine(WorkRoot, "broken-candidate.zip");
        using (var z = ZipFile.Open(brokenZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("ZeroToolbox.exe");
            using var w = new StreamWriter(e.Open());
            w.Write("not a Win32 executable");
        }
        var brokenManifest = ManifestFor(brokenZip, "1.2.0");
        UpdateInstallException? broken = null;
        try { await UpdateInstaller.ApplyAsync(layout, new VerifiedUpdate(brokenManifest, false), brokenZip); }
        catch (UpdateInstallException ex) { broken = ex; }
        Check(broken is { RolledBack: true } && layout.ReadCurrent()?.Version == "1.0.0", "candidate that cannot start is treated as failed self-test");
    }
}
