using System.Reflection;

namespace ZeroToolbox.Core;

/// <summary>Build-time pins embedded by ZeroToolbox.Core.csproj. Only the public key is present here.</summary>
public static class BuildConfig
{
    public static string DefaultApiBaseUrl { get; } = Read(nameof(DefaultApiBaseUrl));
    public static string ReleaseUrlPrefix { get; } = Read(nameof(ReleaseUrlPrefix));
    public static string PinnedUpdatePublicKeySpkiBase64 { get; } = Read(nameof(PinnedUpdatePublicKeySpkiBase64));

    private static string Read(string key) =>
        typeof(BuildConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == key)?.Value
        ?? throw new InvalidOperationException("Missing build metadata: " + key);
}
