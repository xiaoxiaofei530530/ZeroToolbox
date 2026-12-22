using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ZeroToolbox.Core;

namespace AtasToolbox.Hosting
{
    /// <summary>
    /// Owns the authorization gate around the original toolkit. No business window is constructed
    /// until <see cref="LicenseService.ActivateAsync"/> or <see cref="LicenseService.CheckAsync"/> has
    /// produced a server-verified active license, and before any mandatory update is installed.
    /// </summary>
    internal sealed class ToolboxSession : IDisposable
    {
        private readonly Application _app;
        private readonly ToolboxOptions _options;
        private readonly ApiClient _api;
        private readonly InstallLayout _layout;
        private readonly LocalStore _store;
        private readonly LicenseService _licenses;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();

        private Window _gateWindow;
        private MainWindow _businessWindow;
        private UpdateWindow _updateWindow;
        private DispatcherTimer _heartbeat;
        private CancellationTokenSource _authorizationCts;
        private bool _authorized;
        private bool _heartbeatInFlight;
        private bool _verifyingExisting;
        private bool _transitioning;
        private bool _updateBusy;
        private bool _restarting;
        private bool _shuttingDown;
        private bool _disposed;

        public ToolboxSession(Application app, ToolboxOptions options)
        {
            _app = app;
            _options = options;
            _api = new ApiClient(options.ApiBaseUrl);
            _layout = new InstallLayout(options.DataRoot);
            _store = new LocalStore(options.DataRoot);
            _licenses = new LicenseService(_api, _store);
        }

        private string Version => ToolboxOptions.CurrentVersion;

        public async Task StartAsync()
        {
            try
            {
                _layout.EnsureDirectories();
                if (!_store.HasToken)
                {
                    string notice = null;
                    // A file that cannot be unprotected is unusable (for example after a Windows
                    // profile change). Clear only that local credential and ask for a card again.
                    if (File.Exists(Path.Combine(_layout.Root, "token.dpapi")))
                    {
                        TryClearToken();
                        notice = "本机保存的设备凭证无法读取，请重新输入卡密激活。";
                        Log("startup_unusable_local_credential");
                    }
                    else
                    {
                        Log("startup_no_credential");
                    }
                    ShowActivation(notice);
                    return;
                }

                Log("startup_existing_credential");
                EnsureStartupWindow();
                await VerifyExistingAsync();
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log("startup_failed type=" + ex.GetType().Name);
                if (_gateWindow is StartupWindow startup) startup.ShowFailure(RuntimeFailureMessage(ex));
                else
                {
                    try
                    {
                        MessageBox.Show("客户端启动失败，请检查网络、数据目录权限后重试。", "ATAS工具箱",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    catch { }
                    ShutdownApplication();
                }
            }
        }

        private StartupWindow EnsureStartupWindow()
        {
            if (_gateWindow is StartupWindow existing) return existing;
            var window = new StartupWindow { RetryRequested = RetryExistingFromWindow };
            ReplaceGate(window);
            return window;
        }

        private async void RetryExistingFromWindow()
        {
            if (_verifyingExisting || _transitioning || _shuttingDown || _lifetime.IsCancellationRequested) return;
            if (_gateWindow is StartupWindow startup) startup.ShowChecking();
            await VerifyExistingAsync();
        }

        private async Task VerifyExistingAsync()
        {
            if (_verifyingExisting) return;
            _verifyingExisting = true;
            try
            {
                var license = await _licenses.CheckAsync(Version, _lifetime.Token);
                Log("existing_check_ok permanent=" + (license.Permanent ? "true" : "false"));
                _verifyingExisting = false;
                await CompleteAuthorizationAsync(license);
            }
            catch (LicenseRejectedException ex)
            {
                Log("existing_check_rejected code=" + SafeCode(ex.Code));
                TryClearToken();
                if (!_lifetime.IsCancellationRequested && !_shuttingDown)
                    ShowActivation(RejectedMessage(ex.Code));
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested || _shuttingDown) { }
            catch (Exception ex)
            {
                Log("existing_check_deferred type=" + ex.GetType().Name);
                if (!_lifetime.IsCancellationRequested && !_shuttingDown)
                    ShowStartupFailure(CheckFailureMessage(ex));
            }
            finally { _verifyingExisting = false; }
        }

        private void ShowActivation(string notice)
        {
            if (_shuttingDown || _lifetime.IsCancellationRequested) return;
            var window = new AuthorizationWindow(Version, notice) { ActivationRequested = HandleActivationAsync };
            ReplaceGate(window);
        }

        private void ShowStartupFailure(string message)
        {
            if (_shuttingDown || _lifetime.IsCancellationRequested) return;
            StartupWindow window;
            if (_gateWindow is StartupWindow existing)
            {
                window = existing;
            }
            else
            {
                window = new StartupWindow { RetryRequested = RetryExistingFromWindow };
                ReplaceGate(window);
            }
            window.ShowFailure(message);
        }

        /// <summary>Only one gate is live at a time. Closing the replaced gate is not application exit.</summary>
        private void ReplaceGate(Window next)
        {
            var previous = _gateWindow;
            _gateWindow = next;
            _app.MainWindow = next;
            next.Closed += OnGateClosed;
            next.Show();
            if (previous != null && !ReferenceEquals(previous, next)) previous.Close();
        }

        private async Task HandleActivationAsync(string cardCode)
        {
            if (_gateWindow is not AuthorizationWindow window || window.IsBusy || _shuttingDown) return;
            window.SetBusy(true);
            try
            {
                var license = await _licenses.ActivateAsync(cardCode, Version, _lifetime.Token);
                window.ClearCard();
                window.SetBusy(false);
                Log("activation_ok permanent=" + (license.Permanent ? "true" : "false"));
                await CompleteAuthorizationAsync(license);
            }
            catch (ApiException ex)
            {
                Log("activation_rejected code=" + SafeCode(ex.Code));
                if (!_shuttingDown && _gateWindow == window && window.IsLoaded)
                {
                    window.SetBusy(false);
                    window.ShowError(ActivationFailureMessage(ex.Code));
                }
            }
            catch (LicenseRejectedException ex)
            {
                Log("activation_rejected code=" + SafeCode(ex.Code));
                if (!_shuttingDown && _gateWindow == window && window.IsLoaded)
                {
                    window.SetBusy(false);
                    window.ShowError(ActivationFailureMessage(ex.Code));
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested || _shuttingDown) { }
            catch (Exception ex)
            {
                Log("activation_failed type=" + ex.GetType().Name);
                if (!_shuttingDown && _gateWindow == window && window.IsLoaded)
                {
                    window.SetBusy(false);
                    if (ex is TaskCanceledException || ex is TimeoutException)
                        window.ShowError("授权服务器响应超时，请检查网络后重新点击激活。");
                    else if (ex is HttpRequestException)
                        window.ShowError("无法连接授权服务器，请检查网络后重试。");
                    else if (ex is IOException || ex is UnauthorizedAccessException)
                        window.ShowError("无法保存本机授权状态，请检查数据目录权限后重试。");
                    else
                        window.ShowError("激活未完成，请稍后重试。");
                }
            }
        }

        /// <summary>Runs after online activation/verification, and before the original window is created.</summary>
        private async Task CompleteAuthorizationAsync(LicenseInfo license)
        {
            if (_transitioning || _shuttingDown) return;
            _transitioning = true;
            try
            {
                VerifiedUpdate update;
                try
                {
                    var token = _store.LoadToken() ?? throw new LicenseRejectedException("not_activated", "本机尚未激活。");
                    update = await UpdateInstaller.CheckAsync(_api, token, _store.LoadOrCreate().InstallId, Version,
                        BuildConfig.PinnedUpdatePublicKeySpkiBase64, _lifetime.Token);
                    if (update != null)
                        Log("update_found version=" + update.Manifest.Version + " mandatory=" + (update.Mandatory ? "true" : "false"));
                    else
                        Log("update_none");
                }
                catch (ApiException ex) when (ex.HttpStatus == 401 || ex.HttpStatus == 403)
                {
                    Log("update_auth_rejected code=" + SafeCode(ex.Code));
                    TryClearToken();
                    ShowActivation(RejectedMessage(ex.Code));
                    return;
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    Log("update_check_failed type=" + ex.GetType().Name);
                    ShowStartupFailure("许可证已确认有效，但暂时无法确认安全更新要求。请检查网络后重试。");
                    return;
                }

                if (update != null && update.Mandatory)
                {
                    ShowMandatoryUpdate(update);
                    return;
                }

                try
                {
                    EnterBusiness(license);
                }
                catch (Exception ex)
                {
                    Log("business_open_failed type=" + ex.GetType().Name);
                    ShowStartupFailure("授权已通过，但工具箱界面暂时无法打开。请重试；若持续失败，请查看运行日志。");
                    return;
                }

                if (update != null)
                {
                    _ = _app.Dispatcher.BeginInvoke(new Action(() => ShowOptionalUpdate(update)), DispatcherPriority.ApplicationIdle);
                }
            }
            finally { _transitioning = false; }
        }

        private void EnterBusiness(LicenseInfo license)
        {
            // Construct first: if the original WPF view cannot initialize, the gate stays alive.
            var window = new MainWindow();
            _app.MainWindow = window;
            window.Closed += OnBusinessClosed;
            _businessWindow = window;
            _authorized = true;
            _authorizationCts?.Dispose();
            _authorizationCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var previousGate = _gateWindow;
            _gateWindow = null;
            window.Show();
            previousGate?.Close();
            StartHeartbeat();
            Log("business_opened permanent=" + (license.Permanent ? "true" : "false"));
        }

        private void ShowMandatoryUpdate(VerifiedUpdate update)
        {
            Log("mandatory_update_gate version=" + update.Manifest.Version);
            var window = AttachUpdateWindow(update, null);
            ReplaceGate(window);
        }

        private void ShowOptionalUpdate(VerifiedUpdate update)
        {
            if (!_authorized || _businessWindow is null || _shuttingDown || _restarting) return;
            Log("optional_update_prompt version=" + update.Manifest.Version);
            var window = AttachUpdateWindow(update, _businessWindow);
            _app.MainWindow = _businessWindow;
            window.Show();
        }

        private UpdateWindow AttachUpdateWindow(VerifiedUpdate update, Window owner)
        {
            var window = new UpdateWindow(update);
            if (owner != null) window.Owner = owner;
            window.InstallRequested = () => { _ = InstallUpdateAsync(window, update); };
            window.Closed += (sender, args) =>
            {
                if (ReferenceEquals(_updateWindow, sender)) _updateWindow = null;
                if (ReferenceEquals(_gateWindow, sender)) _gateWindow = null;
            };
            _updateWindow = window;
            return window;
        }

        private async Task InstallUpdateAsync(UpdateWindow window, VerifiedUpdate update)
        {
            if (_updateBusy || !ReferenceEquals(_updateWindow, window)) return;
            _updateBusy = true;
            var ct = _authorized && _authorizationCts != null ? _authorizationCts.Token : _lifetime.Token;
            try
            {
                window.ShowDownloading();
                Log("update_download_start version=" + update.Manifest.Version);
                var progress = new Progress<long>(received =>
                {
                    if (ReferenceEquals(_updateWindow, window) && window.IsLoaded) window.ReportProgress(received);
                });
                var archive = await UpdateInstaller.DownloadAsync(_layout, update, progress, ct);
                if (!ReferenceEquals(_updateWindow, window) || !window.IsLoaded) return;
                Log("update_download_verified version=" + update.Manifest.Version);
                window.ShowInstalling();
                var result = await UpdateInstaller.ApplyAsync(_layout, update, archive, ct);
                if (!ReferenceEquals(_updateWindow, window) || !window.IsLoaded) return;
                Log("update_installed version=" + result.Version);
                window.ShowRestarting("新版本 v" + result.Version + " 已安装并通过自检，正在重新进入工具箱…");
                await Task.Delay(450, _lifetime.Token);
                RestartIntoInstalledVersion(result.Version);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _lifetime.IsCancellationRequested)
            {
                Log("update_cancelled");
            }
            catch (Exception ex)
            {
                Log("update_failed type=" + ex.GetType().Name);
                if (ReferenceEquals(_updateWindow, window) && window.IsLoaded)
                    window.ShowFailure(UpdateFailureMessage(ex));
            }
            finally { _updateBusy = false; }
        }

        private void RestartIntoInstalledVersion(string installedVersion)
        {
            if (_restarting || _shuttingDown) return;
            _restarting = true;
            StopHeartbeat();
            _authorized = false;
            _authorizationCts?.Cancel();
            Log("client_restarting version=" + installedVersion);

            var updateWindow = _updateWindow;
            _updateWindow = null;
            if (updateWindow != null) updateWindow.ForceClose();
            var business = _businessWindow;
            _businessWindow = null;
            if (business != null) business.Close();

            try
            {
                Process.Start(BuildRestartStartInfo(installedVersion));
                ShutdownApplication();
            }
            catch (Exception ex)
            {
                Log("restart_launch_failed type=" + ex.GetType().Name);
                _restarting = false;
                MessageBox.Show("新版本已安装，但自动重新启动未成功。请关闭本窗口并重新打开 ZeroToolbox。",
                    "ZeroToolbox 更新", MessageBoxButton.OK, MessageBoxImage.Information);
                ShutdownApplication();
            }
        }

        private ProcessStartInfo BuildRestartStartInfo(string installedVersion)
        {
#if SINGLE_FILE_DISTRIBUTION
            // A single-file release may have been upgraded from a multi-file
            // installation that still has a Launcher beside the managed store.
            // It owns its restart and must always select the new versioned exe.
            var executable = _layout.AppExe(installedVersion);
            var workingDirectory = _layout.VersionDir(installedVersion);
#else
            var launcher = Path.Combine(_layout.Root, "ZeroToolbox.Launcher.exe");
            var useLauncher = File.Exists(launcher);
            var executable = useLauncher ? launcher : _layout.AppExe(installedVersion);
            var workingDirectory = useLauncher ? _layout.Root : _layout.VersionDir(installedVersion);
#endif
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(_layout.Root);
            if (!string.IsNullOrWhiteSpace(_options.Get("api")))
            {
                psi.ArgumentList.Add("--api");
                psi.ArgumentList.Add(_options.ApiBaseUrl);
            }
            if (_options.Has("heartbeat-seconds"))
            {
                psi.ArgumentList.Add("--heartbeat-seconds");
                psi.ArgumentList.Add(_options.HeartbeatInterval.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
            }
            return psi;
        }

        private void StartHeartbeat()
        {
            StopHeartbeat();
            _heartbeat = new DispatcherTimer(DispatcherPriority.Background, _app.Dispatcher)
            {
                Interval = _options.HeartbeatInterval,
            };
            _heartbeat.Tick += Heartbeat_Tick;
            _heartbeat.Start();
            Log("heartbeat_started seconds=" + ((int)_options.HeartbeatInterval.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private void StopHeartbeat()
        {
            if (_heartbeat is null) return;
            _heartbeat.Stop();
            _heartbeat.Tick -= Heartbeat_Tick;
            _heartbeat = null;
        }

        private async void Heartbeat_Tick(object sender, EventArgs e)
        {
            if (_heartbeatInFlight || !_authorized || _transitioning || _restarting || _shuttingDown || _lifetime.IsCancellationRequested) return;
            _heartbeatInFlight = true;
            try
            {
                await _licenses.CheckAsync(Version, _lifetime.Token);
                Log("heartbeat_ok");
            }
            catch (LicenseRejectedException ex)
            {
                Log("heartbeat_rejected code=" + SafeCode(ex.Code));
                TransitionToActivationAfterRejection(ex.Code);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested || !_authorized) { }
            catch (Exception ex)
            {
                // A temporary transport outage does not destroy a still-valid local credential.
                Log("heartbeat_deferred type=" + ex.GetType().Name);
            }
            finally { _heartbeatInFlight = false; }
        }

        /// <summary>Server rejection while business is open: wipe local credential and rebuild only the activation gate.</summary>
        private void TransitionToActivationAfterRejection(string code)
        {
            if (!_authorized || _restarting || _shuttingDown) return;
            _authorized = false;
            _transitioning = true;
            StopHeartbeat();
            _authorizationCts?.Cancel();
            TryClearToken();
            Log("authorization_lost code=" + SafeCode(code));

            var update = _updateWindow;
            _updateWindow = null;
            if (update != null) update.ForceClose();
            var business = _businessWindow;
            _businessWindow = null;
            if (business != null) business.Close();

            _app.MainWindow = null;
            ShowActivation(RejectedMessage(code));
            _transitioning = false;
        }

        private void OnGateClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _gateWindow)) return;
            _gateWindow = null;
            if (_transitioning || _authorized || _restarting || _shuttingDown) return;
            Log("gate_closed_by_user");
            ShutdownApplication();
        }

        private void OnBusinessClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _businessWindow)) return;
            _businessWindow = null;
            if (_transitioning || _restarting || _shuttingDown) return;
            Log("business_closed_by_user");
            _authorized = false;
            StopHeartbeat();
            _authorizationCts?.Cancel();
            ShutdownApplication();
        }

        private void ShutdownApplication()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            _authorized = false;
            _lifetime.Cancel();
            StopHeartbeat();
            _authorizationCts?.Cancel();
            _app.Dispatcher.BeginInvoke(new Action(() => _app.Shutdown(0)), DispatcherPriority.Send);
        }

        private void TryClearToken()
        {
            try { _store.ClearToken(); }
            catch (Exception ex) { Log("local_token_clear_failed type=" + ex.GetType().Name); }
        }

        private void Log(string eventText)
        {
            try { InstallLog.Write(_layout, "client_" + eventText); } catch { }
        }

        private static string SafeCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "unknown";
            foreach (var c in code)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-')) return "unknown";
            return code.Length > 64 ? code.Substring(0, 64) : code;
        }

        private static string RejectedMessage(string code) => code switch
        {
            "not_activated" => "本机尚未激活，请输入卡密。",
            "invalid_token" => "许可证已解绑，或本机设备凭证已失效。请重新输入有效卡密。",
            "license_revoked" => "许可证已被管理员撤销，请联系管理员。",
            "license_expired" => "许可证已到期，请使用新卡密或联系管理员。",
            "bad_response" => "许可证校验响应无效，请重新激活。",
            _ => "当前授权不可用，请重新输入有效卡密。",
        };

        private static string ActivationFailureMessage(string code) => code switch
        {
            "invalid_card" => "卡密无效，请检查是否复制了完整、正确的卡密。",
            "already_bound" => "这张卡密已绑定其他设备。更换设备请联系管理员解绑后再激活。",
            "license_revoked" => "这张卡密已被撤销，请联系管理员。",
            "license_expired" => "这张卡密已到期，请使用有效卡密。",
            "bad_response" => "授权服务返回了无效的激活响应，请稍后重试。",
            "rate_limited" => "操作过于频繁，请稍后再试。",
            _ => "激活未通过（" + SafeCode(code) + "），请检查卡密或联系管理员。",
        };

        private static string CheckFailureMessage(Exception ex)
        {
            if (ex is TaskCanceledException || ex is TimeoutException) return "授权服务器响应超时，请检查网络后重试。";
            if (ex is HttpRequestException) return "无法连接授权服务器，请检查网络连接后重试。";
            if (ex is ApiException api) return "授权服务暂时不可用（" + SafeCode(api.Code) + "），请稍后重试。";
            return "暂时无法确认本机授权，请稍后重试。";
        }

        private static string RuntimeFailureMessage(Exception ex)
        {
            if (ex is TaskCanceledException || ex is TimeoutException) return "授权服务器响应超时，请检查网络后重试。";
            if (ex is HttpRequestException) return "无法连接授权服务器，请检查网络连接后重试。";
            if (ex is ApiException api) return "授权服务暂时不可用（" + SafeCode(api.Code) + "），请稍后重试。";
            if (ex is IOException || ex is UnauthorizedAccessException) return "无法读写本机授权数据，请检查数据目录权限后重试。";
            return "客户端启动失败，请稍后重试或查看运行日志。";
        }

        private static string UpdateFailureMessage(Exception ex)
        {
            if (ex is UpdateVerificationException) return "更新校验未通过，当前版本未改变。请稍后重试或联系支持。";
            if (ex is UpdateInstallException install) return install.Message;
            if (ex is TaskCanceledException || ex is TimeoutException) return "下载更新超时，请检查网络后重试。当前版本未改变。";
            if (ex is HttpRequestException) return "下载更新时网络中断，请检查网络后重试。当前版本未改变。";
            return "本次更新未完成，当前版本保持不变。请稍后重试。";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _shuttingDown = true;
            _authorized = false;
            StopHeartbeat();
            try { _lifetime.Cancel(); } catch { }
            try { _authorizationCts?.Cancel(); } catch { }
            _authorizationCts?.Dispose();
            _lifetime.Dispose();
            _api.Dispose();
        }
    }
}
