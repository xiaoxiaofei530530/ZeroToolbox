using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AtasToolbox.Classic;

namespace AtasToolbox
{
    /// <summary>
    /// 方案 1「经典顶栏」外壳。中间 ATAS / ATASX / Rithmic 注册 胶囊只切换真实页面；
    /// 三个页面各自持有真实控件树、事件与后端，壳本身不模拟状态。
    /// </summary>
    public partial class MainWindow : Window
    {
        private bool _dark;
        private bool _showX;
        private bool _showRithmic;

        public MainWindow()
        {
            InitializeComponent();
            ApplyVisualState();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PlaceWindowOnWorkArea();
            // Integration self-test is opt-in by command-line flag; normal launch stays inert.
            StartVerificationIfRequested();
            StartRithmicVerificationIfRequested();
        }

        private void PlaceWindowOnWorkArea()
        {
            Rect area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        }

        private void ApplyVisualState()
        {
            ThemeManager.Apply(Resources, _dark, RuntimePhase.Idle, PathPhase.AutoSuccess, LoginPhase.Idle);
            ClassicView.SetDarkTheme(_dark);
            XView.SetDarkTheme(_dark);
            RithmicView.SetDarkTheme(_dark);

            ThemeToggleButton.IsChecked = _dark;
            ThemeToggleButton.ApplyTemplate();
            TranslateTransform thumb = ThemeToggleButton.Template.FindName("ThemeThumbTransform", ThemeToggleButton) as TranslateTransform;
            if (thumb != null) thumb.X = _dark ? 85 : 0;

            SolidColorBrush shadowBrush = Resources["WindowShadowColor"] as SolidColorBrush;
            if (shadowBrush != null)
            {
                WindowShadow.Color = shadowBrush.Color;
                WindowShadow.Opacity = _dark ? 0.46 : 0.31;
            }
            UpdateNavigation();
        }

        private void UpdateNavigation()
        {
            ClassicView.Visibility = (!_showX && !_showRithmic) ? Visibility.Visible : Visibility.Collapsed;
            XView.Visibility = _showX ? Visibility.Visible : Visibility.Collapsed;
            RithmicView.Visibility = _showRithmic ? Visibility.Visible : Visibility.Collapsed;
            // 已确认的注册页稿不显示 ATAS 版本徽标；回到 ATAS / ATASX 时恢复原有版本联动。
            VersionPill.Visibility = _showRithmic ? Visibility.Collapsed : Visibility.Visible;
            VersionText.Text = _showX ? "版本 8.0.17.639" : "版本 8.0.16.386";
            PaintSegment(S1AtasButton, !_showX && !_showRithmic);
            PaintSegment(S1XButton, _showX);
            PaintSegment(S1RithmicButton, _showRithmic);
        }

        private void PaintSegment(Button button, bool active)
        {
            button.BorderThickness = new Thickness(0);
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, "HeroBgBrush");
                button.SetResourceReference(Control.ForegroundProperty, "HeroTitleFg");
                button.BorderBrush = Brushes.Transparent;
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(Control.ForegroundProperty, "BodyFg");
                button.BorderBrush = Brushes.Transparent;
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        }

        private void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            _dark = ThemeToggleButton.IsChecked == true;
            ApplyVisualState();
            try { LauncherLog.Write("ui", "toolkit_theme=" + (_dark ? "dark" : "light")); } catch { }
        }

        private void NavAtas_Click(object sender, RoutedEventArgs e)
        {
            _showX = false;
            _showRithmic = false;
            UpdateNavigation();
            try { LauncherLog.Write("ui", "toolkit_page=classic"); } catch { }
        }

        private void NavX_Click(object sender, RoutedEventArgs e)
        {
            _showX = true;
            _showRithmic = false;
            UpdateNavigation();
            try { LauncherLog.Write("ui", "toolkit_page=atashx"); } catch { }
        }

        private async void NavRithmic_Click(object sender, RoutedEventArgs e)
        {
            _showX = false;
            _showRithmic = true;
            UpdateNavigation();
            try { LauncherLog.Write("ui", "toolkit_page=rithmic"); } catch { }
            // 首次进入才启动离屏 WebView2；默认 ATAS 与 ATASX 的启动路径不变。
            await RithmicView.EnsureInitializedAsync();
        }

        private void MinButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try { ClassicView.HandleHostClosing(); } catch { }
            try { XView.HandleHostClosing(); } catch { }
            try { RithmicView.HandleHostClosing(); } catch { }
            try { LauncherLog.Write("ui", "toolkit_closed active_page=" + (_showRithmic ? "rithmic" : (_showX ? "atashx" : "classic"))); } catch { }
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // No maximize affordance: keep the same compact, restorable form factor as the originals.
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        }
    }
}
