using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using ZeroToolbox.Core;

namespace AtasToolbox.Hosting
{
    /// <summary>Non-modal presentation for a signature-verified release. All installation is delegated to Core.</summary>
    public partial class UpdateWindow : Window
    {
        private bool _forceClose;
        private bool _busy;
        private readonly bool _canDismiss;
        private readonly long _expectedSize;

        public Action InstallRequested { get; set; }
        public Action DismissRequested { get; set; }
        public bool CanDismiss => _canDismiss && !_busy;
        public string TargetVersion { get; }

        public UpdateWindow(VerifiedUpdate update)
        {
            if (update is null) throw new ArgumentNullException(nameof(update));
            InitializeComponent();
            TargetVersion = update.Manifest.Version;
            _expectedSize = update.Manifest.Size;
            _canDismiss = !update.Mandatory;
            UpdateTitle.Text = "发现新版本  v" + TargetVersion;
            UpdateSummary.Text = update.Mandatory
                ? "这是必需的安全更新。签名、下载内容与安装自检全部通过后才会切换版本。"
                : "新版本已通过发布签名校验。现在安装，或稍后在方便时更新。";
            RequirementPanel.Visibility = update.Mandatory ? Visibility.Visible : Visibility.Collapsed;
            LaterButton.Visibility = update.Mandatory ? Visibility.Collapsed : Visibility.Visible;
            TopCloseButton.Visibility = update.Mandatory ? Visibility.Collapsed : Visibility.Visible;
            Closing += OnClosing;
        }

        public void SetBusy(bool busy, string installLabel = null)
        {
            _busy = busy;
            InstallButton.IsEnabled = !busy;
            LaterButton.IsEnabled = !busy && _canDismiss;
            if (!string.IsNullOrWhiteSpace(installLabel)) InstallButtonLabel.Text = installLabel;
        }

        public void ShowDownloading()
        {
            UpdateErrorPanel.Visibility = Visibility.Collapsed;
            UpdateProgress.Value = 0;
            UpdatePercentText.Text = "0%";
            UpdateStageText.Text = "下载与校验";
            UpdateStatus.Text = "正在下载更新包，并核对签名清单中的大小与 SHA-256…";
            SetBusy(true, "正在下载…");
        }

        public void ReportProgress(long received)
        {
            var percent = _expectedSize > 0 ? Math.Clamp(received * 100.0 / _expectedSize, 0, 100) : 0;
            UpdateProgress.Value = percent;
            UpdatePercentText.Text = percent.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        public void ShowInstalling()
        {
            UpdateProgress.Value = 100;
            UpdatePercentText.Text = "100%";
            UpdateStageText.Text = "隔离自检与切换";
            UpdateStatus.Text = "下载内容已校验。正在运行新版本的独立自检，通过后切换版本并重新启动…";
            SetBusy(true, "正在安装…");
        }

        public void ShowRestarting(string message)
        {
            UpdateProgress.Value = 100;
            UpdatePercentText.Text = "100%";
            UpdateStageText.Text = "安装完成";
            UpdateStatus.Text = message;
            SetBusy(true, "正在重新进入…");
        }

        public void ShowFailure(string message)
        {
            UpdateErrorText.Text = message;
            UpdateErrorPanel.Visibility = Visibility.Visible;
            UpdateStatus.Text = "本次更新未完成，当前已授权版本保持不变。";
            SetBusy(false, "重试升级");
        }

        public void ForceClose()
        {
            _forceClose = true;
            Close();
        }

        private void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            InstallRequested?.Invoke();
        }

        private void LaterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !_canDismiss) return;
            _forceClose = true;
            Close();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_forceClose) return;
            if (_busy || !_canDismiss)
            {
                e.Cancel = true;
                return;
            }
            _forceClose = true;
            DismissRequested?.Invoke();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }
}
