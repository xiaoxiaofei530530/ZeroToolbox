using System.Text.Json;

namespace ZeroToolbox.Core;

public sealed class LicenseService
{
    private readonly ApiClient _api;
    private readonly LocalStore _store;
    public LicenseService(ApiClient api, LocalStore store) { _api = api; _store = store; }

    public async Task<LicenseInfo> ActivateAsync(string cardCode, string appVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cardCode)) throw new ArgumentException("请输入卡密。", nameof(cardCode));
        var state = _store.LoadOrCreate();
        var res = await _api.ActivateAsync(cardCode, state.InstallId, appVersion, ct);
        if (!res.Ok || string.IsNullOrWhiteSpace(res.LicenseId) || string.IsNullOrWhiteSpace(res.Token) ||
            res.ActivatedAt is null || !ValidValidity(res.Permanent, res.ExpiresAt))
            throw new ApiException(200, "bad_response", "激活响应缺少许可证或令牌。");
        var license = new LicenseInfo(res.LicenseId, "active", res.ExpiresAt, res.ActivatedAt, res.ServerTime, res.Permanent);
        EnsureUsable(license);
        _store.SaveActivation(res.Token, license);
        return license;
    }

    /// <summary>Server truth is checked on every startup; a cached status is never authorization.</summary>
    public async Task<LicenseInfo> CheckAsync(string appVersion, CancellationToken ct = default)
    {
        var token = _store.LoadToken();
        if (token is null) throw new LicenseRejectedException("not_activated", "本机尚未激活，请先输入卡密。");
        var install = _store.LoadOrCreate().InstallId;
        try
        {
            var res = await _api.CheckAsync(token, install, appVersion, ct);
            if (!res.Ok || !res.Valid || string.IsNullOrWhiteSpace(res.LicenseId) || !ValidValidity(res.Permanent, res.ExpiresAt))
                throw new LicenseRejectedException("bad_response", "许可证校验响应无效。");
            var license = new LicenseInfo(res.LicenseId, "active", res.ExpiresAt, res.ActivatedAt, res.ServerTime, res.Permanent);
            EnsureUsable(license);
            _store.SaveVerified(license);
            return license;
        }
        catch (ApiException ex) when (ex.HttpStatus == 401 || ex.HttpStatus == 403)
        {
            _store.ClearToken();
            throw new LicenseRejectedException(ex.Code, ex.Message);
        }
    }

    public static void EnsureUsable(LicenseInfo license)
    {
        if (license.Status != "active")
            throw new LicenseRejectedException("license_" + license.Status, "许可证状态不可用：" + license.Status);
        if (!ValidValidity(license.Permanent, license.ExpiresAt))
            throw new LicenseRejectedException("bad_response", "许可证有效期信息不一致。");
        if (license.Permanent) return;
        if (!DateTimeOffset.TryParse(license.ExpiresAt, out var expires) || expires <= DateTimeOffset.UtcNow)
            throw new LicenseRejectedException("license_expired", "许可证已到期，请续费后重新激活。");
    }

    // Permanent and finite licenses have disjoint representations. A response
    // claiming both, or neither, is rejected instead of being guessed at.
    private static bool ValidValidity(bool permanent, string? expiresAt) =>
        permanent ? expiresAt is null : !string.IsNullOrWhiteSpace(expiresAt);
}
