using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using ZeroToolbox.Core;

namespace AtasToolbox.Hosting
{
    /// <summary>Command-line and install configuration shared by the GUI gate and the headless CLI.</summary>
    internal sealed class ToolboxOptions
    {
        private readonly Dictionary<string, string> _values;

        public bool SelfTest { get; private init; }
        public bool Cli { get; private init; }
        public string CliCommand { get; private init; }
        public string DataRoot { get; private init; }
        public string ApiBaseUrl { get; private init; }
        public TimeSpan HeartbeatInterval { get; private init; }

        public static string CurrentVersion
        {
            get
            {
                var assembly = typeof(ToolboxOptions).Assembly;
                var value = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
                return value.Split('+')[0];
            }
        }

        private ToolboxOptions(Dictionary<string, string> values)
        {
            _values = values;
            SelfTest = values.ContainsKey("self-test");
            values.TryGetValue("cli", out var command);
            Cli = !string.IsNullOrWhiteSpace(command);
            CliCommand = command;
            var rootArg = Value(values, "data-dir");
            var envRoot = Environment.GetEnvironmentVariable("ZEROTOOLBOX_HOME");
            DataRoot = Path.GetFullPath(!string.IsNullOrWhiteSpace(rootArg) ? rootArg
                : !string.IsNullOrWhiteSpace(envRoot) ? envRoot
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZeroToolbox"));
            var apiArg = Value(values, "api");
            var envApi = Environment.GetEnvironmentVariable("ZEROTOOLBOX_API_BASE");
            ApiBaseUrl = !string.IsNullOrWhiteSpace(apiArg) ? apiArg
                : !string.IsNullOrWhiteSpace(envApi) ? envApi : BuildConfig.DefaultApiBaseUrl;
            HeartbeatInterval = TimeSpan.FromSeconds(30);
            if (values.TryGetValue("heartbeat-seconds", out var seconds) && !string.IsNullOrWhiteSpace(seconds))
            {
                if (!int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1 || n > 3600)
                    throw new ArgumentException("--heartbeat-seconds 必须是 1 到 3600 的整数。");
                HeartbeatInterval = TimeSpan.FromSeconds(n);
            }
        }

        public static ToolboxOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < args.Length; i++)
            {
                var raw = args[i];
                if (!raw.StartsWith("--", StringComparison.Ordinal) || raw.Length == 2) continue;
                var key = raw.Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    values[key] = args[++i];
                else
                    values[key] = null;
            }
            if (values.ContainsKey("cli") && string.IsNullOrWhiteSpace(values["cli"]))
                throw new ArgumentException("--cli 需要命令名称。");
            return new ToolboxOptions(values);
        }

        public string Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

        public bool Has(string key) => _values.ContainsKey(key);

        public bool ExpectedSelfTestRoot(string expectedVersion) =>
            string.IsNullOrWhiteSpace(expectedVersion) || string.Equals(expectedVersion, CurrentVersion, StringComparison.Ordinal);

        private static string Value(Dictionary<string, string> values, string key) =>
            values.TryGetValue(key, out var value) ? value : null;
    }
}
