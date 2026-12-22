using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AtasToolbox.Rithmic
{
    /// <summary>
    /// Deterministic, network-free engine used only by --selftest / ATAS_RITHMIC_TEST_MODE=1.
    /// It walks the same visible stages but never creates a mailbox, loads Rithmic, or saves outside a temp fixture.
    /// </summary>
    public sealed class SimulatedRithmicEngine : IRithmicRegistrationEngine
    {
        private bool _running;
        private bool _disposed;
        private TaskCompletionSource<bool> _waitingGate = NewGate();

        public bool PauseAtWaitingEmail { get; set; } = true;
        public int ResetCount { get; private set; }
        public bool IsReady { get; private set; }
        public string Mode { get { return "isolated-simulation"; } }
        public RithmicRunOptions LastOptions { get; private set; }

        private static TaskCompletionSource<bool> NewGate()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async Task InitializeAsync(Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            log("初始化隔离测试引擎（不访问网络）…");
            await Task.Delay(90, cancellationToken);
            IsReady = true;
            log("WebView2 就绪（隔离模拟，页面不会连接 Rithmic）");
        }

        public void ReleaseWaitingEmail()
        {
            _waitingGate.TrySetResult(true);
        }

        public async Task RunAsync(RithmicRunOptions options, IRithmicRegistrationObserver observer, CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            if (_running) return;
            _running = true;
            LastOptions = options.Clone();
            _waitingGate = NewGate();
            try
            {
                observer.ReportStage(RithmicStage.LoadingOcr, "加载 OCR");
                await Task.Delay(115, cancellationToken);
                observer.Log("OCR 引擎就绪（ddddocr common_old · 隔离模拟）");

                observer.ReportStage(RithmicStage.CreatingMail, "创建邮箱");
                await Task.Delay(150, cancellationToken);
                string email = options.TrialDays == 14 ? "luna.le@mail.test" : "mike.reno@mail.test";
                string password = options.TrialDays == 14 ? "Selftest#14d" : "Selftest#30d";
                observer.Log("邮箱就绪: " + email + " (" + options.MailProvider + " · 隔离样本)");

                observer.ReportStage(RithmicStage.OpeningSignup, "打开注册页");
                await Task.Delay(170, cancellationToken);
                observer.Log("注册页 customer=" + options.Customer + "（" + options.TrialLabel + "）");
                observer.Log("表单已加载（隔离模拟页面）");

                observer.ReportStage(RithmicStage.FillingForm, "填表");
                await Task.Delay(190, cancellationToken);
                observer.Log("表单已提交到 GWT model");

                observer.ReportStage(RithmicStage.SolvingCaptcha, "识别验证码");
                await Task.Delay(200, cancellationToken);
                observer.Log("验证码 #1 OCR=7k4m2q（隔离模拟；未调用识别模型或提交验证码）");
                await Task.Delay(190, cancellationToken);
                observer.Log("注册已通过，进入 Welcome 页");

                observer.ReportStage(RithmicStage.SigningAgreements, "签署协议");
                await Task.Delay(150, cancellationToken);
                for (int i = 1; i <= 3; i++) observer.Log("已签署第 " + i + " 份协议（隔离模拟）");
                observer.Log("协议: Agreed=True SelfCertified=True 份数=3");

                observer.ReportStage(RithmicStage.WaitingActivationEmail, "等待激活邮件");
                int polls = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    polls++;
                    observer.Log("临时邮箱轮询 #" + polls + "：暂无激活邮件，稍后重试（隔离模拟）");
                    await Task.Delay(230, cancellationToken);
                    if (!PauseAtWaitingEmail && polls >= 3) break;
                    if (PauseAtWaitingEmail && polls >= 2) break;
                }
                if (PauseAtWaitingEmail) await _waitingGate.Task.WaitAsync(cancellationToken);
                // Polling remains visibly alive while the test fixture holds this stage for a screenshot.
                if (PauseAtWaitingEmail && !_waitingGate.Task.IsCompleted) await _waitingGate.Task.WaitAsync(cancellationToken);

                observer.Log("收到激活邮件: Rithmic Demo Activation（隔离样本）");
                observer.ReportStage(RithmicStage.Activating, "激活");
                await Task.Delay(240, cancellationToken);
                observer.Log("模拟激活成功；没有发送激活请求");

                observer.AccountActivated(new RithmicAccount
                {
                    Email = email,
                    Password = password,
                    Trial = options.TrialLabel,
                    Agreements = "已签署 3 份协议",
                    MailProvider = options.MailProvider,
                    ActivatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                });
                observer.ReportStage(RithmicStage.Completed, "注册成功");
                observer.Log("完成: " + email + " (" + options.TrialLabel + ") 隔离模拟，无真实账号产生");
            }
            catch (OperationCanceledException)
            {
                observer.ReportStage(RithmicStage.Cancelled, "已取消");
                observer.Log("任务已取消");
            }
            finally
            {
                _running = false;
            }
        }

        public async Task ResetAsync(Action<string> log, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            ResetCount++;
            Action<string> sink = log ?? delegate { };
            sink("清理缓存并重建邮箱 …（隔离模拟，不访问网络）");
            await Task.Delay(140, cancellationToken);
            sink("新邮箱: fixture@mail.test (隔离样本，未创建真实邮箱)");
        }

        public void Dispose()
        {
            _disposed = true;
            _waitingGate.TrySetCanceled();
        }
    }

    public static class RithmicRuntime
    {
        public static bool IsSelfTest
        {
            get
            {
                if (String.Equals(Environment.GetEnvironmentVariable("ATAS_RITHMIC_TEST_MODE"), "1", StringComparison.Ordinal)) return true;
                return Environment.GetCommandLineArgs().Any(a =>
                    a.StartsWith("--selftest", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--rithmic-selftest", StringComparison.OrdinalIgnoreCase));
            }
        }

        public static IRithmicRegistrationEngine CreateEngine()
        {
            return IsSelfTest ? (IRithmicRegistrationEngine)new SimulatedRithmicEngine() : new ProductionRithmicEngine();
        }

        public static string AccountDirectory
        {
            get
            {
                if (IsSelfTest)
                {
                    string custom = Environment.GetEnvironmentVariable("ATAS_RITHMIC_TEST_DATA");
                    string dir = String.IsNullOrWhiteSpace(custom)
                        ? Path.Combine(Path.GetTempPath(), "AtasToolbox_RithmicSelfTest", Environment.ProcessId.ToString())
                        : custom;
                    return dir;
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AtasToolbox");
            }
        }
    }
}
