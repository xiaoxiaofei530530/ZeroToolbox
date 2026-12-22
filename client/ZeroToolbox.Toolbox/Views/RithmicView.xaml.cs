using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AtasToolbox.Rithmic;

namespace AtasToolbox.Views
{
    /// <summary>Real Rithmic registration surface. It observes the embedded engine; it never fabricates success.</summary>
    public partial class RithmicView : UserControl, IRithmicRegistrationObserver
    {
        public sealed class LogRecord
        {
            public double Seconds { get; internal set; }
            public string Message { get; internal set; }
            public string Kind { get; internal set; }
            public string Display { get { return "[" + Seconds.ToString("F1", CultureInfo.InvariantCulture) + "] " + Message; } }
        }

        private readonly IRithmicRegistrationEngine _engine;
        private readonly RithmicAccountStore _store;
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly List<LogRecord> _logs = new List<LogRecord>();
        private readonly List<RithmicAccount> _accounts = new List<RithmicAccount>();
        private readonly CancellationTokenSource _initCts = new CancellationTokenSource();
        private CancellationTokenSource _cts;
        private Task _runTask;
        private bool _dark;
        private bool _loaded;
        private bool _ready;
        private bool _initializing;
        private bool _running;
        private bool _resetting;
        private bool _disposed;
        private string _uiMode = "idle";
        private string _initError = "";
        private string _lastError = "";
        private string _stageDetail = "";
        private int _trialDays = 30;
        private string _mailProvider = "mail.tm";

        public RithmicStage CurrentStage { get; private set; } = RithmicStage.Idle;
        public RithmicAccount LatestAccount { get; private set; }
        public string UiMode { get { return _uiMode; } }
        public string Mode { get { return _engine.Mode; } }
        public bool IsRunning { get { return _running; } }
        public bool IsResetting { get { return _resetting; } }
        public bool IsReady { get { return _ready; } }
        public bool IsDarkTheme { get { return _dark; } }
        public bool ConfirmationOpen { get { return ResetConfirmOverlay.Visibility == Visibility.Visible; } }
        public string InitializationError { get { return _initError; } }
        public string SelectedTrial { get { return _trialDays == 14 ? "14 天" : "30 天"; } }
        public string SelectedMailProvider { get { return _mailProvider; } }
        public string AccountArchivePath { get { return _store.FilePath; } }
        public IReadOnlyList<LogRecord> Logs { get { return _logs; } }
        public IReadOnlyList<RithmicAccount> Accounts { get { return _accounts; } }
        public IRithmicRegistrationEngine EngineForTest { get { return _engine; } }

        public RithmicView()
        {
            InitializeComponent();
            RithmicTheme.Apply(Resources, _dark, _uiMode);
            _engine = RithmicRuntime.CreateEngine();
            _store = new RithmicAccountStore(RithmicRuntime.AccountDirectory);
            PreviewKeyDown += RithmicView_PreviewKeyDown;
            PaintSelection();
            UpdateUi();
        }

        public void SetDarkTheme(bool dark)
        {
            _dark = dark;
            RithmicTheme.Apply(Resources, _dark, _uiMode);
        }

        /// <summary>Called on the first navigation to the page, so classic startup does not touch WebView2.</summary>
        public Task EnsureInitializedAsync()
        {
            if (_disposed || _loaded) return Task.CompletedTask;
            _loaded = true;
            return InitializeEngineAsync();
        }

        private async Task InitializeEngineAsync()
        {
            if (_ready || _initializing || _disposed) return;
            _initializing = true;
            _initError = "";
            _clock.Restart();
            try
            {
                await _engine.InitializeAsync(AppendLog, _initCts.Token);
                _ready = true;
                CurrentStage = RithmicStage.Ready;
                _clock.Stop();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _initError = ex.Message;
                CurrentStage = RithmicStage.Failed;
                try
                {
                    var hostDirectory = System.IO.Path.GetDirectoryName(Environment.ProcessPath);
                    if (!string.IsNullOrWhiteSpace(hostDirectory))
                        System.IO.File.AppendAllText(System.IO.Path.Combine(hostDirectory, "rithmic-init-error.log"), DateTime.Now.ToString("o") + " " + ex + Environment.NewLine);
                }
                catch { }
                AppendLog("初始化失败: " + ex.Message);
            }
            finally
            {
                _initializing = false;
                UpdateUi();
            }
        }

        private void SetUiMode(string mode)
        {
            if (_uiMode == mode) return;
            _uiMode = mode;
            RithmicTheme.Apply(Resources, _dark, _uiMode);
        }

        private void PaintSelection()
        {
            PaintSegment(Trial14Button, _trialDays == 14);
            PaintSegment(Trial30Button, _trialDays == 30);
            PaintSegment(MailTmButton, _mailProvider == "mail.tm");
            PaintSegment(MailPlusButton, _mailProvider == "tempmail.plus");
            TrialValueText.Text = SelectedTrial;
            TrialBrokerText.Text = _trialDays == 14 ? "Bulenox" : "AMPGlobal";
        }

        private static void PaintSegment(Button button, bool active)
        {
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, "HeroBgBrush");
                button.Foreground = Brushes.White;
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(Control.ForegroundProperty, "RThBody");
            }
        }

        private void UpdateUi()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action(UpdateUi)); return; }
            bool running = _uiMode == "running";
            bool success = _uiMode == "success";

            RunIdleIcon.Visibility = (!running && !success) ? Visibility.Visible : Visibility.Collapsed;
            RunRunningIcon.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            RunSuccessIcon.Visibility = success ? Visibility.Visible : Visibility.Collapsed;

            if (running)
            {
                RunValueText.Text = "注册中";
                string waitingPill = String.IsNullOrWhiteSpace(_stageDetail) ? "执行中" : _stageDetail;
                RunPillText.Text = CurrentStage == RithmicStage.WaitingActivationEmail ? "等待激活邮件" : waitingPill;
                bool waiting = CurrentStage == RithmicStage.WaitingActivationEmail;
                RunSubText.Text = waiting ? "激活邮件正在发送，请保持窗口开启，流程将自动继续。" : "正在自动执行注册流程，请保持窗口开启，稍候片刻。";
                HeroTitleText.Text = "注册中…";
                HeroSubText.Text = waiting ? "正在等待 Rithmic 激活邮件，\n窗口保持开启，流程自动继续。" : "正在创建临时邮箱并填写注册资料，\n请保持窗口开启。";
                HeroPlayIcon.Visibility = Visibility.Collapsed;
                HeroSpinner.Visibility = Visibility.Visible;
                StartSpinner();
                SettingsHintText.Text = "本次任务完成后恢复可编辑；运行期间请保持窗口开启。";
                HeroTile.Cursor = Cursors.Arrow;
            }
            else if (success)
            {
                RunValueText.Text = "已完成";
                RunPillText.Text = "注册成功";
                string trial = LatestAccount != null && !String.IsNullOrEmpty(LatestAccount.Trial) ? LatestAccount.Trial : SelectedTrial;
                RunSubText.Text = "账号已激活并归档，" + trial + "试用权益已生效。";
                HeroTitleText.Text = "再次注册";
                HeroSubText.Text = "账号已归档，可立即开始\n下一轮 Rithmic 自动注册。";
                HeroPlayIcon.Visibility = Visibility.Visible;
                HeroSpinner.Visibility = Visibility.Collapsed;
                StopSpinner();
                SettingsHintText.Text = "可直接开启下一轮注册，新账号将追加到右侧账号记录。";
                HeroTile.Cursor = Cursors.Hand;
            }
            else
            {
                RunValueText.Text = "待命";
                RunPillText.Text = !String.IsNullOrEmpty(_initError) ? "环境未就绪" : (!String.IsNullOrEmpty(_lastError) ? "运行未完成" : "等待开始");
                if (!String.IsNullOrEmpty(_initError))
                    RunSubText.Text = "初始化未完成：" + _initError + "。请检查 WebView2 Runtime 后重新启动。";
                else if (!String.IsNullOrEmpty(_lastError))
                    RunSubText.Text = "上次运行未完成：" + _lastError + "。可检查日志后重试，或重置环境。";
                else
                    RunSubText.Text = "环境已就绪，点击“开始注册”即可自动执行完整流程。";
                HeroTitleText.Text = "开始注册";
                HeroSubText.Text = "创建临时邮箱，自动完成\nRithmic 注册、协议与激活。";
                HeroPlayIcon.Visibility = Visibility.Visible;
                HeroSpinner.Visibility = Visibility.Collapsed;
                StopSpinner();
                SettingsHintText.Text = "选择试用时长与临时邮箱来源，点击左侧“开始注册”即可自动执行。";
                HeroTile.Cursor = IsResetting ? Cursors.Arrow : Cursors.Hand;
            }

            double settingsOpacity = running ? 0.52 : 1.0;
            TrialSegmentTrack.Opacity = settingsOpacity;
            MailSegmentTrack.Opacity = settingsOpacity;
            Trial14Button.IsEnabled = !running && !_resetting;
            Trial30Button.IsEnabled = !running && !_resetting;
            MailTmButton.IsEnabled = !running && !_resetting;
            MailPlusButton.IsEnabled = !running && !_resetting;
            TrialControlLabel.Opacity = running ? 0.72 : 1.0;
            MailControlLabel.Opacity = running ? 0.72 : 1.0;
            ResetButton.IsEnabled = !_resetting;
            ResetButton.Opacity = running ? 0.40 : 1.0;
            LogCountText.Text = _logs.Count + " 条";
            AccountCountText.Text = _accounts.Count + " 条";
            RecordEmptyState.Visibility = LatestAccount == null ? Visibility.Visible : Visibility.Collapsed;
            RecordItem.Visibility = LatestAccount == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StartSpinner()
        {
            DoubleAnimation animation = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(900))) { RepeatBehavior = RepeatBehavior.Forever };
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }

        private void StopSpinner()
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            SpinnerRotate.Angle = 28;
        }

        private void ClearLogs()
        {
            _logs.Clear();
            LogPanel.Children.Clear();
            LogCountText.Text = "0 条";
        }

        private void AppendLog(string message)
        {
            if (_disposed || String.IsNullOrEmpty(message)) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action<string>(AppendLog), message); return; }
            LogRecord item = new LogRecord { Seconds = _clock.Elapsed.TotalSeconds, Message = message, Kind = ClassifyLog(message) };
            _logs.Add(item);
            LogPanel.Children.Add(BuildLogLine(item));
            LogCountText.Text = _logs.Count + " 条";
            Dispatcher.BeginInvoke(new Action(() => { try { LogScroll.ScrollToEnd(); } catch { } }), DispatcherPriority.Background);
        }

        private static string ClassifyLog(string m)
        {
            if (m.StartsWith("完成:", StringComparison.Ordinal) || m.Contains("注册完成") || m.Contains("凭据已归档")) return "good";
            if (m.Contains("轮询") || m.Contains("等待激活邮件")) return "wait";
            if (m.Contains("注册已通过") || m.Contains("验证码 #") || m.Contains("OCR=")) return "accent";
            return "normal";
        }

        private FrameworkElement BuildLogLine(LogRecord item)
        {
            // The frozen rows keep the exact 12.5 / 19 DIP rhythm of the mockup; long real errors wrap inside the well.
            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock time = new TextBlock { Text = "[" + item.Seconds.ToString("F1", CultureInfo.InvariantCulture) + "]", FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 12.5, Height = 19, LineHeight = 19 };
            time.SetResourceReference(TextBlock.ForegroundProperty, "RThLogTime");
            Grid.SetColumn(time, 0);
            row.Children.Add(time);
            StackPanel msgRow = new StackPanel { Orientation = Orientation.Horizontal };
            if (item.Kind == "wait")
            {
                Ellipse dot = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                dot.SetResourceReference(Shape.FillProperty, "RThRunDot");
                msgRow.Children.Add(dot);
            }
            TextBlock msg = new TextBlock { Text = item.Message, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 12.5, Height = 19, LineHeight = 19, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Message };
            if (item.Kind == "normal")
            {
                msg.FontWeight = FontWeights.Medium;
                msg.SetResourceReference(TextBlock.ForegroundProperty, "RThLogText");
            }
            else if (item.Kind == "good")
            {
                msg.FontWeight = FontWeights.SemiBold;
                msg.SetResourceReference(TextBlock.ForegroundProperty, "RThTagGreenFg");
            }
            else
            {
                msg.FontWeight = FontWeights.SemiBold;
                msg.SetResourceReference(TextBlock.ForegroundProperty, "RThAccent");
            }
            msgRow.Children.Add(msg);
            Grid.SetColumn(msgRow, 1);
            row.Children.Add(msgRow);
            return row;
        }

        private void Trial14_Click(object sender, RoutedEventArgs e) { SelectTrial(14); }
        private void Trial30_Click(object sender, RoutedEventArgs e) { SelectTrial(30); }
        private void SelectTrial(int days)
        {
            if (_running || _resetting || days == _trialDays) return;
            _trialDays = days;
            PaintSelection();
        }
        private void MailTm_Click(object sender, RoutedEventArgs e) { SelectMail("mail.tm"); }
        private void MailPlus_Click(object sender, RoutedEventArgs e) { SelectMail("tempmail.plus"); }
        private void SelectMail(string provider)
        {
            if (_running || _resetting || _mailProvider == provider) return;
            _mailProvider = provider;
            PaintSelection();
        }

        private async void HeroTile_Click(object sender, MouseButtonEventArgs e)
        {
            if (_running || _resetting) return;
            if (!_ready)
            {
                if (!_initializing && !String.IsNullOrEmpty(_initError))
                {
                    await InitializeEngineAsync();
                }
                else if (!_ready)
                {
                    AppendLog("运行环境尚未就绪，请稍候…");
                }
                return;
            }
            await BeginRegistrationAsync();
        }

        private async Task BeginRegistrationAsync()
        {
            if (_running || _resetting || _disposed || !_ready) return;
            ClearLogs();
            _lastError = "";
            _stageDetail = "加载 OCR";
            _clock.Restart();
            _running = true;
            CurrentStage = RithmicStage.LoadingOcr;
            _cts = new CancellationTokenSource();
            SetUiMode("running");
            UpdateUi();
            RithmicRunOptions options = new RithmicRunOptions { TrialDays = _trialDays, MailProvider = _mailProvider };
            try
            {
                _runTask = _engine.RunAsync(options, this, _cts.Token);
                await _runTask;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                CurrentStage = RithmicStage.Failed;
                _running = false;
                _lastError = ex.Message;
                AppendLog("失败: " + ex.Message);
            }
            finally
            {
                _running = false;
                if (_uiMode != "success") SetUiMode("idle");
                UpdateUi();
            }
        }

        public void ReportStage(RithmicStage stage, string detail = "")
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action<RithmicStage, string>(ReportStage), stage, detail); return; }
            if (_disposed) return;
            CurrentStage = stage;
            if (!String.IsNullOrWhiteSpace(detail)) _stageDetail = detail;
            if (stage == RithmicStage.Completed)
            {
                _running = false;
                _lastError = "";
                SetUiMode("success");
            }
            else if (stage == RithmicStage.Failed)
            {
                _running = false;
                if (!_resetting) _lastError = detail;
                if (!_resetting) SetUiMode("idle");
            }
            else if (stage == RithmicStage.Cancelled)
            {
                _running = false;
                if (!_resetting && _uiMode != "success") SetUiMode("idle");
            }
            UpdateUi();
        }

        public void Log(string message) { AppendLog(message); }

        public void AccountActivated(RithmicAccount account)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action<RithmicAccount>(AccountActivated), account); return; }
            if (_disposed || account == null) return;
            LatestAccount = account;
            _accounts.Insert(0, account);
            string error;
            bool saved = _store.TrySave(account, out error);
            if (saved) AppendLog("凭据已归档: " + _store.FilePath);
            else AppendLog("凭据仅记录在本次会话；归档失败: " + error);
            RecordEmailText.Text = account.Email;
            RecordPasswordText.Text = account.Password;
            RecordTrialTag.Text = account.Trial + " · " + (_trialDays == 14 ? "Bulenox" : "AMPGlobal");
            RecordAgreementTag.Text = String.IsNullOrWhiteSpace(account.Agreements) ? "协议已签署" : account.Agreements;
            UpdateUi();
        }

        public void HandleHostClosing()
        {
            if (_disposed) return;
            _disposed = true;
            try { _initCts.Cancel(); } catch { }
            try { if (_cts != null) _cts.Cancel(); } catch { }
            try { _engine.Dispose(); } catch { }
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_resetting || _disposed) return;
            ResetConfirmMessage.Text = _running
                ? "当前注册任务将被取消，浏览器缓存、运行日志与本次会话的账号记录会被清空，并重新创建一个临时邮箱。已写入磁盘的历史归档不会被删除。"
                : "浏览器缓存、运行日志与本次会话的账号记录会被清空，并重新创建一个临时邮箱。已写入磁盘的历史归档不会被删除。";
            ResetConfirmTitle.Text = _running ? "确认取消当前注册并重置？" : "确认清空本次运行状态？";
            ResetConfirmButton.IsEnabled = _ready;
            ResetConfirmOverlay.Visibility = Visibility.Visible;
        }

        private void ResetCancel_Click(object sender, RoutedEventArgs e)
        {
            ResetConfirmOverlay.Visibility = Visibility.Collapsed;
        }

        private void RithmicView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && ConfirmationOpen)
            {
                ResetConfirmOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        private async void ResetConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (_resetting || _disposed) return;
            ResetConfirmOverlay.Visibility = Visibility.Collapsed;
            _resetting = true;
            UpdateUi();
            try
            {
                _cts?.Cancel();
                if (_runTask != null)
                {
                    try { await _runTask; } catch { }
                }
                _running = false;
                ClearLogs();
                LatestAccount = null;
                _accounts.Clear();
                _lastError = "";
                _stageDetail = "";
                CurrentStage = RithmicStage.Idle;
                SetUiMode("idle");
                _clock.Restart();
                UpdateUi();
                await _engine.ResetAsync(AppendLog, CancellationToken.None);
                _ready = true;
                _initError = "";
                CurrentStage = RithmicStage.Ready;
                _clock.Stop();
            }
            catch (Exception ex)
            {
                AppendLog("重置失败: " + ex.Message);
                _lastError = "重置失败：" + ex.Message;
            }
            finally
            {
                _resetting = false;
                UpdateUi();
            }
        }

        private void CopyEmail_Click(object sender, RoutedEventArgs e) { CopyCredential(LatestAccount == null ? "" : LatestAccount.Email, "邮箱", CopyEmailLabel); }
        private void CopyPassword_Click(object sender, RoutedEventArgs e) { CopyCredential(LatestAccount == null ? "" : LatestAccount.Password, "密码", CopyPasswordLabel); }

        private async void CopyCredential(string value, string label, TextBlock feedback)
        {
            if (String.IsNullOrEmpty(value)) return;
            try
            {
                Clipboard.SetText(value);
                feedback.Text = "已复制";
                AppendLog("已复制" + label + "到剪贴板");
                await Task.Delay(1500);
                if (!_disposed) feedback.Text = "复制";
            }
            catch (Exception ex)
            {
                AppendLog("复制" + label + "失败: " + ex.Message);
            }
        }
    }
}
