using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ZeroToolbox.Core;

public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    public Uri BaseUri { get; }

    public ApiClient(string baseUrl, HttpClient? http = null)
    {
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new ArgumentException("API 地址必须是 HTTPS；本机回环测试允许 HTTP。", nameof(baseUrl));
        BaseUri = uri;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _ownsHttp = http is null;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZeroToolbox/1.0");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public Task<ActivateResponse> ActivateAsync(string cardCode, string installId, string appVersion, CancellationToken ct = default) =>
        PostAsync<ActivateResponse>("api/activate",
            new ActivateRequest(cardCode.Trim(), installId, appVersion), ct);

    public Task<CheckResponse> CheckAsync(string token, string installId, string appVersion, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "api/check"))
        {
            Content = JsonContent.Create(new CheckRequest(installId, appVersion), options: WireJson.Options),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return SendAsync<CheckResponse>(req, ct);
    }

    public Task<UpdateResponse> CheckUpdatesAsync(
        string token, string installId, string appVersion, string platform, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "api/update"))
        {
            Content = JsonContent.Create(new UpdateRequest(installId, appVersion, platform), options: WireJson.Options),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return SendAsync<UpdateResponse>(req, ct);
    }

    private Task<T> PostAsync<T>(string path, object body, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, path))
        {
            Content = JsonContent.Create(body, options: WireJson.Options),
        };
        return SendAsync<T>(req, ct);
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            ApiError? err = null;
            try { err = JsonSerializer.Deserialize<ErrorEnvelope>(text, WireJson.Options)?.Error; } catch (JsonException) { }
            throw new ApiException((int)res.StatusCode, err?.Code ?? "http_error", err?.Message ?? $"HTTP {(int)res.StatusCode}");
        }
        try
        {
            return JsonSerializer.Deserialize<T>(text, WireJson.Options)
                ?? throw new ApiException((int)res.StatusCode, "bad_response", "服务器返回了空响应");
        }
        catch (JsonException ex)
        {
            throw new ApiException((int)res.StatusCode, "bad_response", "无法解析服务器响应：" + ex.Message);
        }
    }

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
