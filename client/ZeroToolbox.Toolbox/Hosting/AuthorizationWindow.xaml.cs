using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace AtasToolbox.Hosting
{
    /// <summary>The only place where a card code is entered. The plaintext card is never persisted or logged.</summary>
    public partial class AuthorizationWindow : Window
    {
        public Func<string, Task> ActivationRequested { get; set; }
        public bool IsBusy { get; private set; }

        public AuthorizationWindow(string version, string notice = null)
        {
            InitializeComponent();
            VersionText.Text = "v" + version;
            if (!string.IsNullOrWhiteSpace(notice)) ShowNotice(notice);
            Loaded += (_, _) => CardInput.Focus();
        }

        // PasswordBox keeps the visual presentation masked while the value is
        // used only in memory for the current activation request.
        public string CardText => CardInput.Password.Trim();

        public void ClearCard()
        {
            CardInput.Clear();
            HideMessage();
        }

        public void SetBusy(bool busy)
        {
            IsBusy = busy;
            CardInput.IsEnabled = !busy;
            ActivateButton.IsEnabled = !busy && CardText.Length > 0;
            ActivateButtonLabel.Text = busy ? "正在验证并绑定设备…" : "激活并进入工具箱";
            ActivateButtonArrow.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        }

        public void ShowError(string message)
        {
            ErrorPanel.Background = System.Windows.Media.Brushes.White;
            ErrorPanel.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xF0, 0xEE));
            ErrorText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA9, 0x2A, 0x20));
            ErrorText.Text = message;
            ErrorPanel.Visibility = Visibility.Visible;
        }

        public void ShowNotice(string message) => ShowError(message);
        public void HideMessage()
        {
            ErrorText.Text = "";
            ErrorPanel.Visibility = Visibility.Collapsed;
        }

        private void CardInput_PasswordChanged(object sender, RoutedEventArgs e)
        {
            CardPlaceholder.Visibility = CardInput.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (IsBusy) return;
            ActivateButton.IsEnabled = CardText.Length > 0;
            if (!string.IsNullOrEmpty(ErrorText.Text)) HideMessage();
        }

        private async void ActivateButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsBusy || CardText.Length == 0) return;
            var handler = ActivationRequested;
            if (handler is null) return;
            await handler(CardText);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
