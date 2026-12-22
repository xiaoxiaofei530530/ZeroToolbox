using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using ZeroToolbox.Core;

namespace AtasToolbox.Hosting
{
    /// <summary>
    /// The headless surface used by the signed updater and for diagnostics. It never opens a window
    /// and never prints the stored device token or a card code.
    /// </summary>
    internal static class HeadlessCommands
    {
        private static readonly string[] EmbeddedComponents =
        {
            "RithmicAutoRegister.rithmicre.common_old.onnx",
            "RithmicAutoRegister.rithmicre.charset_old.txt",
            "ATASLauncherB.ATAS.Unlock.Hook.dll.bin",
            "ATASLauncherB.0Harmony.dll.bin",
            "ATASLauncherB.RuntimeConfig.template.json",
            "ATASXL.Backend.ATAS.X.Unlock.Hook.dll.bin",
            "ATASXL.Backend.0Harmony.dll.bin",
            "ATASXL.Backend.RuntimeConfig.template.json",
            "ATASXL.Backend.RuntimeConfig.official.json",
        };

        public static int SelfTest(ToolboxOptions options)
        {
            try
            {
                var expected = options.Get("expected-version");
                if (!options.ExpectedSelfTestRoot(expected))
                    throw new InvalidOperationException($"version mismatch: exe={ToolboxOptions.CurrentVersion} expected={expected}");
                var assembly = typeof(App).Assembly;
                if (assembly.GetType("AtasToolbox.MainWindow", false) is not Type main ||
                    !typeof(Window).IsAssignableFrom(main) ||
                    assembly.GetType("AtasToolbox.Views.ClassicLauncherView", false) is null ||
                    assembly.GetType("AtasToolbox.Views.XLauncherView", false) is null ||
                    assembly.GetType("AtasToolbox.Views.RithmicView", false) is null)
                    throw new InvalidOperationException("toolbox windows unavailable");
                if (typeof(UpdateSignature).Assembly.GetName().Name != "ZeroToolbox.Core" ||
                    typeof(LicenseService).Assembly != typeof(UpdateSignature).Assembly)
                    throw new InvalidOperationException("authorization runtime unavailable");
                foreach (var name in EmbeddedComponents)
                {
                    using var stream = assembly.GetManifestResourceStream(name);
                    if (stream is null || stream.Length == 0)
                        throw new InvalidOperationException("embedded component unavailable: " + name);
                }

                // Exercise the extracted native OCR runtime, not just the embedded model bytes.
                // This catches missing or mismatched onnxruntime.dll in a single-file release.
                using (var ocr = RithmicAutoRegister.DdddOcr.Create())
                {
                    if (ocr is null || !ocr.IsReady)
                        throw new InvalidOperationException("embedded OCR runtime unavailable");
                }
                // Probe the WebView2 managed wrapper and bundled native loader. A normal
                // Windows installation provides the separate Evergreen browser runtime.
                // Its absence is reported but does not block the Classic toolbox.
                try
                {
                    var browserVersion = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                    if (string.IsNullOrWhiteSpace(browserVersion))
                        throw new InvalidOperationException("WebView2 runtime version unavailable");
                }
                catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
                {
                    Console.Error.WriteLine("SELF_TEST_NOTE WebView2 Runtime not installed; Rithmic browser requires Microsoft Edge WebView2 Runtime");
                }

                var layout = new InstallLayout(options.DataRoot);
                layout.EnsureDirectories();
                var probe = Path.Combine(layout.UpdatesDir, ".selftest-" + Guid.NewGuid().ToString("N"));
                try
                {
                    File.WriteAllText(probe, "ok");
                    if (File.ReadAllText(probe) != "ok") throw new IOException("storage readback failed");
                }
                finally
                {
                    if (File.Exists(probe)) File.Delete(probe);
                }
                Console.WriteLine($"SELF_TEST_OK {ToolboxOptions.CurrentVersion}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELF_TEST_FAIL " + ex.Message);
                return 1;
            }
        }

        public static async Task<int> RunCliAsync(ToolboxOptions options)
        {
            try
            {
                using var client = new ApiClient(options.ApiBaseUrl);
                var store = new LocalStore(options.DataRoot);
                var version = ToolboxOptions.CurrentVersion;
                var licenses = new LicenseService(client, store);
                object payload;
                switch (options.CliCommand)
                {
                    case "activate":
                        var card = options.Get("card") ?? Environment.GetEnvironmentVariable("ZEROTOOLBOX_CARD");
                        var license = await licenses.ActivateAsync(card ?? "", version);
                        payload = new { ok = true, license, install_id = store.LoadOrCreate().InstallId, version };
                        break;
                    case "check":
                        var checkedLicense = await licenses.CheckAsync(version);
                        payload = new { ok = true, license = checkedLicense, version };
                        break;
                    case "update-check":
                        var found = await UpdateInstaller.CheckAsync(client, RequireToken(store), store.LoadOrCreate().InstallId,
                            version, BuildConfig.PinnedUpdatePublicKeySpkiBase64);
                        payload = new { ok = true, update_available = found is not null, verified = found is not null, mandatory = found?.Mandatory ?? false, version = found?.Manifest.Version };
                        break;
                    case "update-apply":
                        var currentLicense = await licenses.CheckAsync(version);
                        var update = await UpdateInstaller.CheckAsync(client, RequireToken(store), store.LoadOrCreate().InstallId,
                            version, BuildConfig.PinnedUpdatePublicKeySpkiBase64);
                        if (update is null) { payload = new { ok = true, update_available = false, installed = false, version }; break; }
                        var layout = new InstallLayout(options.DataRoot);
                        var archive = await UpdateInstaller.DownloadAsync(layout, update);
                        var result = await UpdateInstaller.ApplyAsync(layout, update, archive);
                        payload = new { ok = true, update_available = true, installed = true, mandatory = update.Mandatory, result, license = currentLicense };
                        break;
                    default:
                        throw new ArgumentException("未知 CLI 命令：" + options.CliCommand);
                }
                Console.WriteLine(JsonSerializer.Serialize(payload, WireJson.Options));
                return 0;
            }
            catch (Exception ex)
            {
                var code = ex switch
                {
                    ApiException ax => ax.Code,
                    LicenseRejectedException lx => lx.Code,
                    UpdateVerificationException => "update_verification_failed",
                    UpdateInstallException => "update_install_failed",
                    HttpRequestException => "network_error",
                    TaskCanceledException => "network_timeout",
                    ArgumentException => "invalid_argument",
                    _ => "unexpected_error",
                };
                Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = new { code, message = ex.Message } }, WireJson.Options));
                return 1;
            }
        }

        private static string RequireToken(LocalStore store) =>
            store.LoadToken() ?? throw new LicenseRejectedException("not_activated", "本机尚未激活。");
    }
}
