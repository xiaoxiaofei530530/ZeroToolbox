using System.Net;
using System.Security.Cryptography;

namespace ZeroToolbox.Core;

public static class UpdateDownloader
{
    public static async Task DownloadAsync(
        string url, long expectedSize, string expectedSha256, string destination,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new UpdateVerificationException("下载地址必须是 HTTPS。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // GitHub release URLs redirect to a signed CDN URL. The downloaded bytes are
        // still bound to the pinned signature through the exact size and SHA-256.
        using var handler = new HttpClientHandler { AllowAutoRedirect = true };
        using var http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
        await DownloadWithClientAsync(http, uri, expectedSize, expectedSha256, destination, progress, ct);
    }

    /// <summary>Core transfer used by DownloadAsync; a client may be injected by the test suite.</summary>
    public static async Task DownloadWithClientAsync(
        HttpClient http, Uri uri, long expectedSize, string expectedSha256, string destination,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
            throw new UpdateVerificationException("下载地址必须是 HTTPS。");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new UpdateInstallException("下载重定向到了非 HTTPS 地址。", false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new UpdateInstallException($"下载服务器返回 HTTP {(int)response.StatusCode}。", false);
        if (response.Content.Headers.ContentLength is long advertised && advertised != expectedSize)
            throw new UpdateInstallException("下载 Content-Length 与签名清单不一致。", false);

        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            while (true)
            {
                var n = await input.ReadAsync(buffer, ct);
                if (n == 0) break;
                total += n;
                if (total > expectedSize)
                    throw new UpdateInstallException("下载内容超过签名清单的大小限制。", false);
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                hash.AppendData(buffer, 0, n);
                progress?.Report(total);
            }
            await output.FlushAsync(ct);
            output.Flush(true);
            if (total != expectedSize)
                throw new UpdateInstallException("下载内容大小与签名清单不一致。", false);
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(expectedSha256)))
                throw new UpdateInstallException("下载内容 SHA-256 与签名清单不一致。", false);
        }
        catch
        {
            try { if (File.Exists(destination)) File.Delete(destination); } catch { }
            throw;
        }
    }
}
