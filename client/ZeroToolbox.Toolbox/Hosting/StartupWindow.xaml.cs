using System;
using System.Windows;
using System.Windows.Input;

namespace AtasToolbox.Hosting
{
    /// <summary>Shown only while an existing device credential is being verified. No card input lives here.</summary>
    public partial class StartupWindow : Window
    {
        public Action RetryRequested { get; set; }

        public StartupWindow()
        {
            InitializeComponent();
            Loaded += (_, _) => RetryButton.Focus();
        }

        public void ShowChecking()
        {
            CheckingBadge.Visibility = Visibility.Visible;
            FailureBadge.Visibility = Visibility.Collapsed;
            CheckingProgress.Visibility = Visibility.Visible;
            FailureActions.Visibility = Visibility.Collapsed;
            StartupTitle.Text = "正在验证本机授权";
            StartupMessage.Text = "正在连接固定授权服务，确认许可证与设备状态…";
            StartupTitle.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x17, 0x2C, 0x4B));
            Title = "ATAS工具箱 · 正在验证授权";
        }

        public void ShowFailure(string message)
        {
            CheckingBadge.Visibility = Visibility.Collapsed;
            FailureBadge.Visibility = Visibility.Visible;
            CheckingProgress.Visibility = Visibility.Collapsed;
            FailureActions.Visibility = Visibility.Visible;
            StartupTitle.Text = "暂时无法确认授权";
            StartupTitle.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8B, 0x32, 0x29));
            StartupMessage.Text = message;
            Title = "ATAS工具箱 · 授权校验暂不可用";
        }

        private void RetryButton_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }
}
