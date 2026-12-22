using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RithmicAutoRegister;

namespace AtasToolbox.Rithmic
{
    /// <summary>
    /// Production registration engine. The signup/form/captcha/agreement/activation logic is the
    /// original RithmicAutoRegister flow; only WinForms chrome and the old three status labels are
    /// replaced by the toolkit view. The browser remains off-screen, exactly as in the reference.
    /// </summary>
    internal sealed class ProductionRithmicEngine : IRithmicRegistrationEngine
    {
        private readonly SignupWorker _worker;
        private readonly string _cacheDir;
        private RithmicSignup _signup;
        private DdddOcr _ocr;
        private TwoCaptchaSolver _twoCaptcha;
        private MailApi _mail;
        private string _mailProvider = "mail.tm";
        private bool _running;
        private bool _disposed;

        public bool IsReady { get { return _signup != null; } }
        public string Mode { get { return "production"; } }

        internal ProductionRithmicEngine()
        {
            // Keep the browser profile beside the application. Besides making the portable
            // folder self-contained, this avoids restricted TEMP/AppData profiles on locked-down
            // hosts where WebView2 can create an environment but not its controller.
            _cacheDir = Path.Combine(AppContext.BaseDirectory, "RithmicData");
            Directory.CreateDirectory(_cacheDir);
            // A WPF Dispatcher loop is not a WinForms message loop. WebView2's controller must be
            // created and driven on a real STA WinForms UI thread, so the original browser flow
            // lives on a dedicated hidden worker instead of the toolkit's visible window thread.
            _worker = new SignupWorker();
            _worker.Start();
        }

        public async Task InitializeAsync(Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            await _worker.InvokeAsync(() => InitializeOnWorkerAsync(log, cancellationToken));
        }

        private async Task InitializeOnWorkerAsync(Action<string> log, CancellationToken cancellationToken)
        {
            if (_signup != null) return;
            Action<string> sink = log ?? delegate { };
            sink("初始化 WebView2 …");
            RithmicSignup signup = new RithmicSignup(_worker.Browser, sink);
            await signup.InitAsync(_cacheDir);
            cancellationToken.ThrowIfCancellationRequested();
            _signup = signup;
            sink("WebView2 就绪（页面离屏运行，界面只输出文字日志）");
        }

        public async Task RunAsync(RithmicRunOptions options, IRithmicRegistrationObserver observer, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            await _worker.InvokeAsync(() => RunOnWorkerAsync(options, observer, cancellationToken));
        }

        private async Task RunOnWorkerAsync(RithmicRunOptions options, IRithmicRegistrationObserver observer, CancellationToken cancellationToken)
        {
            if (_running) return;
            if (_signup == null)
            {
                observer.Log("WebView2 尚未就绪");
                return;
            }
            _running = true;
            _mailProvider = options.MailProvider ?? "mail.tm";
            int mailRetries = 0;
            try
            {
                while (true)
                {
                    try
                    {
                        await RunAttemptAsync(options, observer, cancellationToken);
                        return;
                    }
                    catch (MailCollisionException collision)
                    {
                        observer.ReportStage(RithmicStage.ReplacingMail, "邮箱撞号");
                        observer.Log("邮箱 " + collision.Address + " 已被占用，换号重试");
                        if (mailRetries >= 2)
                        {
                            observer.ReportStage(RithmicStage.Failed, "邮箱撞号");
                            observer.Log("连续撞号 3 次，放弃本次注册");
                            return;
                        }
                        mailRetries++;
                        observer.Log("重建邮箱（第 " + mailRetries + " 次）…");
                        _mail = new MailApi();
                        await CreateMailWithRetryAsync(observer, cancellationToken);
                        observer.Log("新邮箱: " + _mail.Address);
                        try
                        {
                            if (_worker.Browser.CoreWebView2 != null)
                                await _worker.Browser.CoreWebView2.Profile.ClearBrowsingDataAsync((CoreWebView2BrowsingDataKinds)96);
                        }
                        catch { }
                        // Reference retried by calling StartAsync inside its catch, while _running was still set.
                        // The loop keeps the intended three-attempt policy and actually performs the retry.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                observer.ReportStage(RithmicStage.Cancelled, "已取消");
                observer.Log("任务已取消");
            }
            catch (Exception ex)
            {
                observer.ReportStage(RithmicStage.Failed, ex.Message);
                observer.Log("失败: " + ex.Message);
            }
            finally
            {
                _running = false;
            }
        }

        private async Task RunAttemptAsync(RithmicRunOptions options, IRithmicRegistrationObserver observer, CancellationToken ct)
        {
            string customer = options.Customer;
            string trialLabel = options.TrialLabel;
            ct.ThrowIfCancellationRequested();

            observer.ReportStage(RithmicStage.LoadingOcr, "加载 OCR");
            if (_ocr == null) _ocr = await Task.Run(() => DdddOcr.Create(), ct);
            if (_twoCaptcha == null) _twoCaptcha = new TwoCaptchaSolver();
            observer.Log("OCR 引擎就绪（ddddocr common_old）");

            observer.ReportStage(RithmicStage.CreatingMail, "创建邮箱");
            _mail = new MailApi();
            await CreateMailWithRetryAsync(observer, ct);
            observer.Log("邮箱就绪: " + _mail.Address + " (" + _mail.Provider + ")");

            observer.ReportStage(RithmicStage.OpeningSignup, "打开注册页");
            observer.Log("注册页 customer=" + customer + "（" + trialLabel + "）");
            if (!await _signup.OpenSignupAsync(customer: customer)) throw new Exception("注册表单加载超时");
            observer.Log("表单已加载");

            RithmicSignup.Profile profile = new RithmicSignup.Profile
            {
                Email = _mail.Address,
                Password = _mail.Password,
                FirstName = Pick(new[] { "Mike", "Eric", "John", "Luna", "Nina" }),
                LastName = Pick(new[] { "Reno", "Huan", "Le", "Gao", "Qian" }),
                Phone = Pick(new[] { "138", "139", "153", "180", "186" }) + Random.Shared.Next(10000000, 99999999)
            };
            ct.ThrowIfCancellationRequested();
            observer.ReportStage(RithmicStage.FillingForm, "填表");
            await _signup.FillFormAsync(profile);
            observer.Log("表单已提交到 GWT model");
            await Task.Delay(1200, ct);

            observer.ReportStage(RithmicStage.SolvingCaptcha, "识别验证码");
            if (!await SolveCaptchaLoopAsync(observer, ct, 14)) throw new Exception("验证码连续 14 次未通过");
            observer.Log("注册已通过，进入 Welcome 页");

            observer.ReportStage(RithmicStage.SigningAgreements, "签署协议");
            RithmicSignup.AgreementResult agreement = await _signup.SignAgreementsAsync();
            observer.Log("协议: Agreed=" + agreement.Agreed + " SelfCertified=" + agreement.Certified + " 份数=" + agreement.Agrees);
            if (!agreement.Ok) throw new Exception("协议签署未完成");
            ct.ThrowIfCancellationRequested();

            observer.ReportStage(RithmicStage.WaitingActivationEmail, "等待激活邮件");
            string link = await WaitActivationLinkAsync(observer, ct, 300000);
            if (string.IsNullOrEmpty(link)) throw new Exception("未收到激活邮件（" + _mail.Address + "，可稍后用该地址手动查收）");
            observer.Log("已提取激活链接");

            observer.ReportStage(RithmicStage.Activating, "激活");
            RithmicSignup.ActivationResult activation = await _signup.ActivateAsync(link);
            if (!activation.Activated) throw new Exception("激活失败: " + activation.Note);

            string email = _mail.Address, password = _mail.Password;
            observer.AccountActivated(new RithmicAccount
            {
                Email = email,
                Password = password,
                Trial = trialLabel,
                Agreements = "已签署 " + agreement.Agrees + " 份协议",
                MailProvider = _mailProvider,
                ActivatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            });
            observer.ReportStage(RithmicStage.Completed, "注册成功");
            observer.Log("完成: " + email + " (" + trialLabel + ") " + activation.Note);
        }

        public async Task ResetAsync(Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            await _worker.InvokeAsync(() => ResetOnWorkerAsync(log, cancellationToken));
        }

        private async Task ResetOnWorkerAsync(Action<string> log, CancellationToken cancellationToken)
        {
            if (_running) return;
            Action<string> sink = log ?? delegate { };
            try
            {
                try
                {
                    if (_worker.Browser.CoreWebView2 != null)
                        await _worker.Browser.CoreWebView2.Profile.ClearBrowsingDataAsync((CoreWebView2BrowsingDataKinds)96);
                }
                catch { }
                _mail = new MailApi();
                await CreateMailWithRetryAsync(new SimpleLogObserver(sink), cancellationToken);
                sink("新邮箱: " + _mail.Address);
            }
            catch (OperationCanceledException)
            {
                sink("重置已取消");
                throw;
            }
            catch (Exception ex)
            {
                sink("重置失败: " + ex.Message);
                throw;
            }
        }

        private async Task CreateMailWithRetryAsync(IRithmicRegistrationObserver observer, CancellationToken ct)
        {
            Exception last = null;
            for (int i = 1; i <= 3; i++)
            {
                try
                {
                    await _mail.CreateAsync(_mailProvider);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    observer.Log("邮箱创建第 " + i + " 次失败: " + ex.Message);
                    if (i < 3) await Task.Delay(4000, ct);
                }
            }
            throw last ?? new Exception("邮箱创建失败");
        }

        private async Task<bool> SolveCaptchaLoopAsync(IRithmicRegistrationObserver observer, CancellationToken ct, int maxRounds)
        {
            string lastSig = "";
            for (int round = 1; round <= maxRounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                byte[] png = await _signup.CaptureCaptchaPngAsync();
                if (png == null || png.Length < 400)
                {
                    await _signup.ClickRefreshAsync();
                    await Task.Delay(1200, ct);
                    continue;
                }
                string signature = png.Length + ":" + png[10];
                if (signature == lastSig)
                {
                    await _signup.ClickRefreshAsync();
                    await Task.Delay(1400, ct);
                    continue;
                }
                lastSig = signature;
                string code = "";
                try { code = await Task.Run(() => _ocr.Recognize(png), ct); } catch { }
                string detail = string.IsNullOrEmpty(_ocr.LastDetail) ? "" : " [" + _ocr.LastDetail + "]";
                observer.Log("验证码 #" + round + " OCR=" + code + detail);
                if (!DdddOcr.IsPlausible(code))
                {
                    await _signup.ClickRefreshAsync();
                    await Task.Delay(1400, ct);
                    continue;
                }
                if (await _signup.SubmitCaptchaAsync(code)) return true;
                observer.Log("验证码 #" + round + " 已填入 '" + _signup.LastInjected + "'，页面未进入 Welcome");
                string error = await _signup.GetErrorTextAsync();
                observer.Log("验证码 #" + round + " 未通过" + (string.IsNullOrEmpty(error) ? "" : ("（" + error + "）")));
                if (await _signup.DetectAlreadyRegisteredAsync()) throw new MailCollisionException(_mail.Address);
                string body = await _signup.BodyTextAsync();
                if (body.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    observer.Log("页面提示邮箱已存在，判定撞号");
                    throw new MailCollisionException(_mail.Address);
                }
                await _signup.ClickRefreshAsync();
                await Task.Delay(1500, ct);
            }
            return false;
        }

        private async Task<string> WaitActivationLinkAsync(IRithmicRegistrationObserver observer, CancellationToken ct, int timeoutMs)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            int interval = 3000;
            int poll = 0;
            HashSet<string> seen = new HashSet<string>();
            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    poll++;
                    List<MailApi.MailItem> list = await _mail.ListAsync();
                    bool found = false;
                    foreach (MailApi.MailItem item in list)
                    {
                        if (!string.IsNullOrEmpty(item.Id) && !seen.Contains(item.Id) && MailApi.LooksLikeRithmic(item))
                        {
                            seen.Add(item.Id);
                            string link = MailApi.ExtractActivationLink(await _mail.GetAsync(item.Id));
                            if (!string.IsNullOrEmpty(link))
                            {
                                observer.Log("收到激活邮件: " + item.Subject);
                                return link;
                            }
                        }
                    }
                    if (!found) observer.Log("临时邮箱轮询 #" + poll + "：暂无激活邮件，稍后重试");
                    interval = 3000;
                }
                catch (MailApi.RateLimitedException ex)
                {
                    interval = Math.Max(3000, ex.RetryAfterMs);
                    observer.Log("邮箱限流，重试间隔 " + interval / 1000 + "s");
                }
                catch (Exception ex)
                {
                    observer.Log("收信失败: " + ex.Message);
                }
                await Task.Delay(interval, ct);
            }
            return "";
        }

        private static string Pick(string[] values) { return values[Random.Shared.Next(values.Length)]; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _signup?.Dispose(); } catch { }
            try { _worker.Dispose(); } catch { }
        }

        private sealed class MailCollisionException : Exception
        {
            public string Address { get; }
            public MailCollisionException(string address) : base("邮箱已被占用: " + address) { Address = address; }
        }

        private sealed class SimpleLogObserver : IRithmicRegistrationObserver
        {
            private readonly Action<string> _log;
            public SimpleLogObserver(Action<string> log) { _log = log; }
            public void ReportStage(RithmicStage stage, string detail = "") { }
            public void Log(string message) { _log(message); }
            public void AccountActivated(RithmicAccount account) { }
        }

        /// <summary>
        /// Owns the WebView2 controller and a WinForms message pump on one STA thread.
        /// Every RithmicSignup call is marshaled here; its awaits resume on the same UI context.
        /// </summary>
        private sealed class SignupWorker : IDisposable
        {
            private readonly TaskCompletionSource<object> _started = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            private Thread _thread;
            private OffscreenBrowserForm _host;
            private int _stopped;

            public WebView2 Browser { get; private set; }

            public void Start()
            {
                _thread = new Thread(ThreadMain) { IsBackground = true, Name = "ATAS Rithmic WebView2" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                _started.Task.GetAwaiter().GetResult();
            }

            private void ThreadMain()
            {
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    _host = new OffscreenBrowserForm();
                    Browser = new WebView2 { Location = new Point(0, 0), Size = new Size(1280, 1000), TabStop = false };
                    _host.Controls.Add(Browser);
                    _host.Show();
                    _started.TrySetResult(null);
                    Application.Run(_host);
                }
                catch (Exception ex)
                {
                    _started.TrySetException(ex);
                }
            }

            public async Task InvokeAsync(Func<Task> action)
            {
                if (Volatile.Read(ref _stopped) != 0 || _host == null || _host.IsDisposed || !_host.IsHandleCreated)
                    throw new ObjectDisposedException("Rithmic WebView2 worker");
                TaskCompletionSource<object> completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                _host.BeginInvoke(new Action(async delegate
                {
                    try
                    {
                        Task task = action();
                        if (task != null) await task;
                        completion.TrySetResult(null);
                    }
                    catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                }));
                await completion.Task;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
                OffscreenBrowserForm host = _host;
                if (host != null && host.IsHandleCreated && !host.IsDisposed)
                {
                    try
                    {
                        host.BeginInvoke(new Action(delegate
                        {
                            try { Browser?.Dispose(); } catch { }
                            try { host.Close(); } catch { }
                        }));
                    }
                    catch { }
                }
                try { if (_thread != null) _thread.Join(3000); } catch { }
            }
        }

        private sealed class OffscreenBrowserForm : Form
        {
            public OffscreenBrowserForm()
            {
                Text = "ATAS工具箱 · Rithmic 注册引擎";
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-6000, -6000);
                Size = new Size(1280, 1000);
                TabStop = false;
            }
        }
    }
}
