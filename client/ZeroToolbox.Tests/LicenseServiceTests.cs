using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ZeroToolbox.Core;

namespace ZeroToolbox.Tests;

internal static partial class Program
{
    private sealed class JsonHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handle;
        public JsonHandler(Func<HttpRequestMessage, HttpResponseMessage> handle) => _handle = handle;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_handle(request));
    }

    private static HttpResponseMessage JsonResponse(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body, WireJson.Options), Encoding.UTF8, "application/json") };

    private static ApiClient StubClient(Func<HttpRequestMessage, HttpResponseMessage> handler, out HttpMessageHandler transport)
    {
        transport = new JsonHandler(handler);
        return new ApiClient("https://license.invalid", new HttpClient(transport));
    }

    private static async Task TestLicenseServiceAsync()
    {
        const string installId = "0123456789abcdef0123456789abcdef";
        const string licenseId = "permanent-license-id";
        const string token = "fixture-device-token";
        var activatedAt = "2026-12-22T12:00:00.000Z";

        {
            var dir = Path.Combine(WorkRoot, "license-permanent-activate");
            var store = new LocalStore(dir);
            var install = store.LoadOrCreate().InstallId;
            using var client = StubClient(req =>
            {
                Check(req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/activate", "permanent activation posts to activate endpoint");
                return JsonResponse(new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = (string?)null, permanent = true, server_time = activatedAt });
            }, out var transport);
            var service = new LicenseService(client, store);
            var license = await service.ActivateAsync("ZT-SYNTHETIC-PERMANENT", "1.2.0-test");
            using (transport) { }
            Check(license.Permanent && license.ExpiresAt is null && license.ActivatedAt == activatedAt && license.Status == "active", "permanent activation accepted without a fake expiry");
            var persisted = store.LoadOrCreate();
            Check(persisted.Permanent && persisted.ExpiresAt is null && persisted.LicenseId == licenseId && persisted.InstallId == install, "permanent activation persists explicit flag and null expiry");
            Check(store.HasToken && !File.ReadAllText(Path.Combine(dir, "token.dpapi")).Contains(token), "permanent device token remains DPAPI protected");
            Check(!File.ReadAllText(Path.Combine(dir, "license-state.json")).Contains(token), "permanent license state never stores the device token");
        }

        {
            var dir = Path.Combine(WorkRoot, "license-permanent-check");
            var store = new LocalStore(dir);
            var install = store.LoadOrCreate().InstallId;
            store.SaveToken(token);
            using var client = StubClient(req =>
            {
                Check(req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/api/check", "permanent check posts to check endpoint");
                Check(req.Headers.Authorization?.Scheme == "Bearer" && req.Headers.Authorization.Parameter == token, "permanent check sends device token as bearer");
                return JsonResponse(new { ok = true, valid = true, license_id = licenseId, activated_at = activatedAt, expires_at = (string?)null, permanent = true, server_time = activatedAt });
            }, out var transport);
            var service = new LicenseService(client, store);
            var license = await service.CheckAsync("1.2.0-test");
            using (transport) { }
            Check(license.Permanent && license.ExpiresAt is null && license.Status == "active", "server-confirmed permanent check accepted without local expiry");
            var persisted = store.LoadOrCreate();
            Check(persisted.Permanent && persisted.ExpiresAt is null && persisted.LicenseId == licenseId && store.HasToken, "permanent check persists explicit flag and retains token");
            Check(!File.ReadAllText(Path.Combine(dir, "license-state.json")).Contains(token), "permanent check state never stores the device token");
        }

        {
            var dir = Path.Combine(WorkRoot, "license-contradictions");
            var store = new LocalStore(dir);
            var future = DateTimeOffset.UtcNow.AddYears(10).ToString("O");
            var invalidActivations = new (string Name, object Body)[]
            {
                ("permanent-with-date", new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = future, permanent = true, server_time = activatedAt }),
                ("permanent-without-date-no-flag", new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = (string?)null, server_time = activatedAt }),
                ("finite-null-date", new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = (string?)null, permanent = false, server_time = activatedAt }),
            };
            foreach (var (name, body) in invalidActivations)
            {
                var isolated = new LocalStore(Path.Combine(WorkRoot, "license-contradiction-" + name));
                using var client = StubClient(_ => JsonResponse(body), out var transport);
                await ThrowsAsync<ApiException>(() => new LicenseService(client, isolated).ActivateAsync("ZT-SYNTHETIC-INVALID", "1.2.0-test"), "activation rejects contradictory validity: " + name);
                using (transport) { }
                Check(!isolated.HasToken && isolated.LoadOrCreate().LicenseId is null, "contradictory activation never caches a token or license: " + name);
            }
            using (var malformed = StubClient(_ => JsonResponse(new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = (string?)null, permanent = "true", server_time = activatedAt }), out var transport))
            {
                await ThrowsAsync<ApiException>(() => new LicenseService(malformed, store).ActivateAsync("ZT-SYNTHETIC-INVALID", "1.2.0-test"), "non-boolean permanent marker rejected");
            }
            Check(store.LoadOrCreate().LicenseId is null, "rejected activation leaves no cached license");

            // Rolling upgrades: a finite response from the previous server omits
            // the optional boolean and remains valid under its original expiry.
            var legacy = new LocalStore(Path.Combine(WorkRoot, "license-legacy-finite-activate"));
            using var legacyClient = StubClient(_ => JsonResponse(new { ok = true, license_id = licenseId, token, activated_at = activatedAt, expires_at = future, server_time = activatedAt }), out var legacyTransport);
            var legacyLicense = await new LicenseService(legacyClient, legacy).ActivateAsync("ZT-SYNTHETIC-FINITE", "1.2.0-test");
            using (legacyTransport) { }
            Check(!legacyLicense.Permanent && legacyLicense.ExpiresAt == future && legacy.HasToken && !legacy.LoadOrCreate().Permanent, "legacy finite activation without permanent flag remains valid");
        }

        {
            var dir = Path.Combine(WorkRoot, "license-check-rejections");
            var store = new LocalStore(dir);
            store.SaveToken(token);
            var invalidChecks = new (string Name, object Body)[]
            {
                ("permanent-with-date", new { ok = true, valid = true, license_id = licenseId, activated_at = activatedAt, expires_at = DateTimeOffset.UtcNow.AddYears(10).ToString("O"), permanent = true, server_time = activatedAt }),
                ("finite-with-null-date", new { ok = true, valid = true, license_id = licenseId, activated_at = activatedAt, expires_at = (string?)null, permanent = false, server_time = activatedAt }),
                ("finite-without-date", new { ok = true, valid = true, license_id = licenseId, activated_at = activatedAt, permanent = false, server_time = activatedAt }),
                ("invalid-not-valid", new { ok = true, valid = false, license_id = licenseId, activated_at = activatedAt, expires_at = (string?)null, permanent = true, server_time = activatedAt }),
            };
            foreach (var (name, body) in invalidChecks)
            {
                using var client = StubClient(_ => JsonResponse(body), out var transport);
                await ThrowsAsync<LicenseRejectedException>(() => new LicenseService(client, store).CheckAsync("1.2.0-test"), "check rejects invalid validity response: " + name);
                using (transport) { }
            }
            Check(!store.LoadOrCreate().Permanent && store.LoadOrCreate().LicenseId is null, "invalid check responses do not cache a license");

            using (var revoked = StubClient(_ => JsonResponse(new { ok = false, error = new { code = "license_revoked", message = "revoked fixture" } }, HttpStatusCode.Forbidden), out var transport))
            {
                var ex = await CaptureAsync(() => new LicenseService(revoked, store).CheckAsync("1.2.0-test"));
                Check(ex is LicenseRejectedException { Code: "license_revoked" }, "revoked permanent license is still rejected by the server");
            }
            Check(!store.HasToken, "revocation clears a previously stored device token");
        }

        CheckPermanentUsability();

        {
            var dir = Path.Combine(WorkRoot, "license-old-state");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "license-state.json"),
                "{\"install_id\":\"" + installId + "\",\"license_id\":\"old-id\",\"status\":\"active\",\"expires_at\":\"2027-01-01T00:00:00.000Z\",\"activated_at\":\"" + activatedAt + "\",\"last_verified_at\":\"" + activatedAt + "\"}");
            var old = new LocalStore(dir).LoadOrCreate();
            Check(old.InstallId == installId && old.LicenseId == "old-id" && !old.Permanent && old.ExpiresAt == "2027-01-01T00:00:00.000Z", "pre-permanent cached state loads as finite without inventing a permanent license");
        }
    }

    private static void CheckPermanentUsability()
    {
        var activated = DateTimeOffset.UtcNow.ToString("O");
        var permanent = new LicenseInfo("permanent-id", "active", null, activated, activated, true);
        LicenseService.EnsureUsable(permanent);
        Check(true, "active permanent license passes without an expiry timestamp");
        Throws<LicenseRejectedException>(() => LicenseService.EnsureUsable(permanent with { Status = "revoked" }), "revoked permanent license is never usable locally");
        Throws<LicenseRejectedException>(() => LicenseService.EnsureUsable(permanent with { Status = "expired" }), "expired status is never usable locally");
        Throws<LicenseRejectedException>(() => LicenseService.EnsureUsable(permanent with { ExpiresAt = DateTimeOffset.UtcNow.AddYears(20).ToString("O") }), "permanent license with simultaneous expiry is rejected");
        Throws<LicenseRejectedException>(() => LicenseService.EnsureUsable(new LicenseInfo("finite-id", "active", null, activated, activated)), "finite license without expiry is never treated as permanent");
        Throws<LicenseRejectedException>(() => LicenseService.EnsureUsable(new LicenseInfo("finite-id", "active", DateTimeOffset.UtcNow.AddDays(-1).ToString("O"), activated, activated)), "finite license in the past is still rejected");
        LicenseService.EnsureUsable(new LicenseInfo("finite-id", "active", DateTimeOffset.UtcNow.AddDays(1).ToString("O"), activated, activated));
        Check(true, "finite license with future expiry remains usable");
    }

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception ex) { return ex; }
    }
}
