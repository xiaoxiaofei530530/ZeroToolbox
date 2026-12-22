using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AtasToolbox.Rithmic;

namespace AtasToolbox
{
    /// <summary>
    /// Opt-in integration test for the Rithmic registration page. It drives the shipped WPF controls
    /// and is hard-locked to the network-free simulated engine; it is never loaded by a normal launch.
    /// </summary>
    public partial class MainWindow
    {
        private string _rithmicReportPath;
        private string _rithmicExportDir;
        private bool _rithmicSelfTestRequested;

        private void StartRithmicVerificationIfRequested()
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (String.Equals(arg, "--rithmic-selftest", StringComparison.OrdinalIgnoreCase))
                    _rithmicSelfTestRequested = true;
                else if (arg.StartsWith("--rithmic-report=", StringComparison.OrdinalIgnoreCase))
                    _rithmicReportPath = arg.Substring("--rithmic-report=".Length).Trim('"');
                else if (arg.StartsWith("--rithmic-export=", StringComparison.OrdinalIgnoreCase))
                    _rithmicExportDir = arg.Substring("--rithmic-export=".Length).Trim('"');
            }
            if (!_rithmicSelfTestRequested) return;

            DispatcherTimer delay = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            delay.Interval = TimeSpan.FromMilliseconds(1300);
            delay.Tick += async (s, args) =>
            {
                delay.Stop();
                try { await RunRithmicIntegrationSelfTestAsync(_rithmicReportPath, _rithmicExportDir); }
                finally { Close(); }
            };
            delay.Start();
        }

        private static bool WaitForRithmic(Func<bool> condition, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                System.Threading.Thread.Sleep(25);
            }
            return true;
        }

        private async Task<bool> WaitForRithmicAsync(Func<bool> condition, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > timeoutMs) return false;
                await Task.Delay(25);
            }
            return true;
        }

        private void RequireRithmic(List<Dictionary<string, object>> checks, string name, bool passed, object detail)
        {
            RequireRithmic(checks, name, passed, detail, null);
        }

        private void RequireRithmic(List<Dictionary<string, object>> checks, string name, bool passed, object detail, string message)
        {
            Check(checks, name, passed, detail);
            if (!passed)
                throw new InvalidOperationException("Required check failed: " + name + " · " + (message ?? (detail == null ? "" : detail.ToString())));
        }

        private void RaiseHeroRithmic()
        {
            MouseButtonEventArgs e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left);
            e.RoutedEvent = UIElement.MouseLeftButtonUpEvent;
            e.Source = RithmicView.HeroTile;
            RithmicView.HeroTile.RaiseEvent(e);
        }

        private static IEnumerable<T> RithmicVisuals<T>(DependencyObject root) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T) yield return (T)child;
                foreach (T nested in RithmicVisuals<T>(child)) yield return nested;
            }
        }

        private static string RithmicBounds(FrameworkElement element, FrameworkElement root)
        {
            Point p = element.TranslatePoint(new Point(0, 0), root);
            return String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#},{1:0.#} {2:0.#}x{3:0.#}", p.X, p.Y, element.ActualWidth, element.ActualHeight);
        }

        private async Task<Dictionary<string, object>> TakeRithmicStateAsync(string label, string exportDir)
        {
            UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Render);
            UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Render);
            Dictionary<string, object> s = new Dictionary<string, object>();
            s["label"] = label;
            s["activePage"] = _showRithmic ? "Rithmic 注册" : (_showX ? "ATASX" : "ATAS");
            s["dark"] = _dark;
            s["rithmicDark"] = RithmicView.IsDarkTheme;
            s["classicVisible"] = ClassicView.Visibility == Visibility.Visible;
            s["xVisible"] = XView.Visibility == Visibility.Visible;
            s["rithmicVisible"] = RithmicView.Visibility == Visibility.Visible;
            s["engineMode"] = RithmicView.Mode;
            s["uiMode"] = RithmicView.UiMode;
            s["stage"] = RithmicView.CurrentStage.ToString();
            s["ready"] = RithmicView.IsReady;
            s["selectedTrial"] = RithmicView.SelectedTrial;
            s["selectedProvider"] = RithmicView.SelectedMailProvider;
            s["runValue"] = TextOf(RithmicView, "RunValueText");
            s["runPill"] = TextOf(RithmicView, "RunPillText");
            s["runSubtitle"] = TextOf(RithmicView, "RunSubText");
            s["trialTileValue"] = TextOf(RithmicView, "TrialValueText");
            s["trialTileBroker"] = TextOf(RithmicView, "TrialBrokerText");
            s["heroTitle"] = TextOf(RithmicView, "HeroTitleText");
            s["heroSubtitle"] = TextOf(RithmicView, "HeroSubText");
            s["spinnerVisible"] = RithmicView.HeroSpinner.Visibility == Visibility.Visible;
            s["playVisible"] = RithmicView.HeroPlayIcon.Visibility == Visibility.Visible;
            s["resetEnabled"] = RithmicView.ResetButton.IsEnabled;
            s["trialButtonsEnabled"] = RithmicView.Trial14Button.IsEnabled && RithmicView.Trial30Button.IsEnabled;
            s["mailButtonsEnabled"] = RithmicView.MailTmButton.IsEnabled && RithmicView.MailPlusButton.IsEnabled;
            s["recordVisible"] = RithmicView.RecordItem.Visibility == Visibility.Visible;
            s["emptyVisible"] = RithmicView.RecordEmptyState.Visibility == Visibility.Visible;
            s["recordEmail"] = TextOf(RithmicView, "RecordEmailText");
            s["recordPasswordLength"] = TextOf(RithmicView, "RecordPasswordText") == null ? 0 : (TextOf(RithmicView, "RecordPasswordText") ?? "").Length;
            s["recordTrialTag"] = TextOf(RithmicView, "RecordTrialTag");
            s["recordStatusTag"] = TextOf(RithmicView, "RecordStatusTag");
            s["recordAgreementTag"] = TextOf(RithmicView, "RecordAgreementTag");
            s["copyEmailLabel"] = TextOf(RithmicView, "CopyEmailLabel");
            s["copyPasswordLabel"] = TextOf(RithmicView, "CopyPasswordLabel");
            s["logCount"] = RithmicView.Logs.Count;
            s["logCountText"] = TextOf(RithmicView, "LogCountText");
            s["logs"] = RithmicView.Logs.Select(l => l.Message).ToList();
            s["accountCount"] = RithmicView.Accounts.Count;
            s["accountCountText"] = TextOf(RithmicView, "AccountCountText");
            s["accounts"] = RithmicView.Accounts.Select(a => new Dictionary<string, object>
            {
                { "email", a.Email }, { "trial", a.Trial }, { "agreements", a.Agreements },
                { "mailProvider", a.MailProvider }, { "activatedAt", a.ActivatedAt },
                { "passwordIsFixture", a.Password == "Selftest#30d" || a.Password == "Selftest#14d" }
            }).ToList();
            s["confirmationOpen"] = RithmicView.ConfirmationOpen;
            s["confirmTitle"] = TextOf(RithmicView, "ResetConfirmTitle");
            s["rBody"] = ResourceText(RithmicView, "RThBody");
            s["rHeadline"] = ResourceText(RithmicView, "RThHeadline");
            s["rRunValue"] = ResourceText(RithmicView, "RThRunValue");
            s["rPageMode"] = RithmicView.UiMode;
            if (!String.IsNullOrWhiteSpace(exportDir))
            {
                Directory.CreateDirectory(exportDir);
                string file = Path.Combine(exportDir, label + ".png");
                await Task.Delay(100);
                UpdateLayout();
                CapturePng(file);
                s["screenshot"] = file;
            }
            return s;
        }

        private async Task RunRithmicIntegrationSelfTestAsync(string reportPath, string exportDir)
        {
            Dictionary<string, object> report = new Dictionary<string, object>();
            List<Dictionary<string, object>> checks = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> states = new List<Dictionary<string, object>>();
            report["tool"] = "ATAS工具箱 · Rithmic 注册融合";
            report["timestamp"] = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz");
            report["executable"] = Environment.ProcessPath;
            report["testSwitch"] = "ATAS_RITHMIC_TEST_MODE=1 + --rithmic-selftest";
            report["networkPolicy"] = "模拟引擎不创建邮箱、不加载 Rithmic、不调用 OCR、不发送激活请求；归档仅写入隔离临时目录。";
            report["window"] = new Dictionary<string, object> { { "width", Width }, { "height", Height }, { "actualWidth", ActualWidth }, { "actualHeight", ActualHeight }, { "title", Title } };

            bool clipboardTouched = false;
            bool clipboardHadText = false;
            string clipboardBefore = null;
            try
            {
                SimulatedRithmicEngine sim = RithmicView.EngineForTest as SimulatedRithmicEngine;
                RequireRithmic(checks, "isolated_engine_hard_lock", sim != null && RithmicView.Mode == "isolated-simulation" && Environment.GetEnvironmentVariable("ATAS_RITHMIC_TEST_MODE") == "1", RithmicView.Mode, "拒绝执行任何非隔离引擎。");
                report["engineType"] = RithmicView.EngineForTest.GetType().FullName;
                report["engineMode"] = RithmicView.Mode;
                report["archive"] = RithmicView.AccountArchivePath;
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string testDataRoot = Environment.GetEnvironmentVariable("ATAS_RITHMIC_TEST_DATA");
                string expectedIsolatedRoot = String.IsNullOrWhiteSpace(testDataRoot) ? Path.GetTempPath() : testDataRoot;
                RequireRithmic(checks, "archive_outside_production_appdata", !RithmicView.AccountArchivePath.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase) && Path.GetFullPath(RithmicView.AccountArchivePath).StartsWith(Path.GetFullPath(expectedIsolatedRoot), StringComparison.OrdinalIgnoreCase), RithmicView.AccountArchivePath);

                // ---------- Default launch: classic ATAS, light, three-part title bar ----------
                await Task.Delay(120);
                UpdateLayout();
                string titleToolbox = TextOf(this, "TitleText");
                TextBlock titleBlock = RithmicVisuals<TextBlock>(TitleBar).FirstOrDefault(t => t.Text == "ATAS工具箱");
                List<string> titleTexts = RithmicVisuals<TextBlock>(TitleBar).Select(t => t.Text).ToList();
                string[] subtitleFragments = { "TOOLKIT", "BENTO", "TRADER", "LAUNCHER" };
                bool subtitleAbsent = titleBlock != null && titleBlock.Text == "ATAS工具箱" && !titleTexts.Any(t => subtitleFragments.Any(f => (t ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0));
                RequireRithmic(checks, "title_english_subtitle_removed", subtitleAbsent, String.Join(" | ", titleTexts));
                RequireRithmic(checks, "default_atas_page_visible", ClassicView.Visibility == Visibility.Visible && XView.Visibility == Visibility.Collapsed && RithmicView.Visibility == Visibility.Collapsed && !_showX && !_showRithmic, "ATAS visible, ATASX and Rithmic collapsed");
                RequireRithmic(checks, "default_theme_light", !_dark && !RithmicView.IsDarkTheme && !ClassicView.IsDarkTheme && !XView.IsDarkTheme, "host and all three pages");
                RequireRithmic(checks, "rithmic_not_initialized_before_navigation", !RithmicView.IsReady && RithmicView.Logs.Count == 0, "no engine work during classic startup");
                RequireRithmic(checks, "default_version_classic", VersionPill.Visibility == Visibility.Visible && VersionText.Text == "版本 8.0.16.386", VersionText.Text);

                string navAtas = Convert.ToString(S1AtasButton.Content);
                string navX = Convert.ToString(S1XButton.Content);
                string navR = Convert.ToString(S1RithmicButton.Content);
                RequireRithmic(checks, "three_title_bar_labels", navAtas == "ATAS" && navX == "ATASX" && navR == "Rithmic 注册", navAtas + " / " + navX + " / " + navR);
                string boundsAtas = RithmicBounds(S1AtasButton, TitleBar);
                string boundsX = RithmicBounds(S1XButton, TitleBar);
                string boundsR = RithmicBounds(S1RithmicButton, TitleBar);
                Point px = S1XButton.TranslatePoint(new Point(0, 0), TitleBar);
                Point pr = S1RithmicButton.TranslatePoint(new Point(0, 0), TitleBar);
                Point pa = S1AtasButton.TranslatePoint(new Point(0, 0), TitleBar);
                RequireRithmic(checks, "rithmic_nav_is_third_segment_right_of_atasx", pa.X < px.X && px.X < pr.X && pr.X + S1RithmicButton.ActualWidth <= TitleBar.ActualWidth && Math.Abs(S1AtasButton.ActualWidth - 82) < 2 && Math.Abs(S1XButton.ActualWidth - 92) < 2 && Math.Abs(S1RithmicButton.ActualWidth - 130) < 2, boundsAtas + " / " + boundsX + " / " + boundsR);
                RequireRithmic(checks, "default_blue_slider_on_atas", ReferenceEquals(Resources["HeroBgBrush"], S1AtasButton.Background) && !ReferenceEquals(Resources["HeroBgBrush"], S1RithmicButton.Background), "ATAS selected");
                report["titleBarTexts"] = titleTexts;
                report["navBoundsRelativeToTitleBar"] = new Dictionary<string, object> { { "ATAS", boundsAtas }, { "ATASX", boundsX }, { "Rithmic 注册", boundsR } };
                states.Add(await TakeRithmicStateAsync("00-回归-默认ATAS-浅色", exportDir));

                // ---------- Enter Rithmic; only now is the isolated engine initialized ----------
                RaiseClick(S1RithmicButton);
                bool ready = await WaitForRithmicAsync(() => RithmicView.IsReady && RithmicView.Visibility == Visibility.Visible, 5000);
                RequireRithmic(checks, "rithmic_engine_initializes_on_entry", ready && sim.IsReady && String.IsNullOrEmpty(RithmicView.InitializationError), ready ? "ready" : "timeout: " + RithmicView.InitializationError);
                RequireRithmic(checks, "rithmic_revealed_originals_hidden", RithmicView.Visibility == Visibility.Visible && ClassicView.Visibility == Visibility.Collapsed && XView.Visibility == Visibility.Collapsed && _showRithmic && !_showX, "only Rithmic visible");
                RequireRithmic(checks, "rithmic_blue_slider_and_version_hidden_like_mock", ReferenceEquals(Resources["HeroBgBrush"], S1RithmicButton.Background) && S1RithmicButton.Foreground == Resources["HeroTitleFg"] && VersionPill.Visibility == Visibility.Collapsed, "third segment active; version pill hidden only on Rithmic");
                Dictionary<string, object> lightIdle = await TakeRithmicStateAsync("rithmic-light-idle", exportDir);
                states.Add(lightIdle);
                RequireRithmic(checks, "idle_structure_matches_mock", (string)lightIdle["uiMode"] == "idle" && (string)lightIdle["stage"] == "Ready" && (string)lightIdle["runValue"] == "待命" && (string)lightIdle["runPill"] == "等待开始" && (string)lightIdle["heroTitle"] == "开始注册" && (bool)lightIdle["playVisible"] && !(bool)lightIdle["spinnerVisible"] && (bool)lightIdle["emptyVisible"] && !(bool)lightIdle["recordVisible"], (string)lightIdle["runValue"] + " / " + (string)lightIdle["heroTitle"]);
                RequireRithmic(checks, "idle_defaults_and_enabled_controls", (string)lightIdle["selectedTrial"] == "30 天" && (string)lightIdle["selectedProvider"] == "mail.tm" && (string)lightIdle["trialTileBroker"] == "AMPGlobal" && (bool)lightIdle["trialButtonsEnabled"] && (bool)lightIdle["mailButtonsEnabled"] && (bool)lightIdle["resetEnabled"], "30 天 / mail.tm / AMPGlobal");
                RequireRithmic(checks, "idle_logs_are_real_isolated_init_logs", (int)lightIdle["logCount"] == 2 && ((List<string>)lightIdle["logs"]).All(m => m.Contains("隔离") || m.Contains("不访问网络")), String.Join(" | ", (List<string>)lightIdle["logs"]));
                string rLightIdle = (string)lightIdle["rBody"];

                // ---------- Theme affects the third page too ----------
                ThemeToggleButton.IsChecked = true;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                Dictionary<string, object> darkIdle = await TakeRithmicStateAsync("rithmic-dark-idle", exportDir);
                states.Add(darkIdle);
                string rDarkIdle = (string)darkIdle["rBody"];
                RequireRithmic(checks, "dark_theme_applies_to_rithmic_shell_and_classic", _dark && RithmicView.IsDarkTheme && ClassicView.IsDarkTheme && XView.IsDarkTheme, "host + three pages");
                RequireRithmic(checks, "dark_switches_rithmic_palette_not_state", rDarkIdle != rLightIdle && (string)darkIdle["uiMode"] == "idle" && (string)darkIdle["runValue"] == "待命" && (string)darkIdle["heroTitle"] == "开始注册", rLightIdle + " → " + rDarkIdle);
                ThemeToggleButton.IsChecked = false;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                Dictionary<string, object> lightAgain = await TakeRithmicStateAsync("rithmic-light-idle-return", null);
                RequireRithmic(checks, "theme_round_trip_restores_rithmic_palette", !_dark && !RithmicView.IsDarkTheme && (string)lightAgain["rBody"] == rLightIdle && (string)lightAgain["uiMode"] == "idle", "light → dark → light");

                // ---------- Both trial and both mail choices are wired ----------
                RaiseClick(RithmicView.Trial14Button);
                await Task.Delay(70);
                RequireRithmic(checks, "trial14_selects_bulenox_and_blue_slider", RithmicView.SelectedTrial == "14 天" && TextOf(RithmicView, "TrialValueText") == "14 天" && TextOf(RithmicView, "TrialBrokerText") == "Bulenox" && ReferenceEquals(RithmicView.FindResource("HeroBgBrush"), RithmicView.Trial14Button.Background), "14 天 / Bulenox");
                RaiseClick(RithmicView.Trial30Button);
                await Task.Delay(70);
                RequireRithmic(checks, "trial30_selects_ampglobal", RithmicView.SelectedTrial == "30 天" && TextOf(RithmicView, "TrialValueText") == "30 天" && TextOf(RithmicView, "TrialBrokerText") == "AMPGlobal" && ReferenceEquals(RithmicView.FindResource("HeroBgBrush"), RithmicView.Trial30Button.Background), "30 天 / AMPGlobal");
                RaiseClick(RithmicView.MailPlusButton);
                await Task.Delay(70);
                RequireRithmic(checks, "mail_plus_selection", RithmicView.SelectedMailProvider == "tempmail.plus" && ReferenceEquals(RithmicView.FindResource("HeroBgBrush"), RithmicView.MailPlusButton.Background) && !ReferenceEquals(RithmicView.FindResource("HeroBgBrush"), RithmicView.MailTmButton.Background), "tempmail.plus active");
                RaiseClick(RithmicView.MailTmButton);
                await Task.Delay(70);
                RequireRithmic(checks, "mail_tm_selection", RithmicView.SelectedMailProvider == "mail.tm" && ReferenceEquals(RithmicView.FindResource("HeroBgBrush"), RithmicView.MailTmButton.Background), "mail.tm active");

                // Remember text clipboard merely to restore it after verifying real copy buttons.
                try
                {
                    clipboardHadText = Clipboard.ContainsText();
                    if (clipboardHadText) clipboardBefore = Clipboard.GetText();
                }
                catch { clipboardHadText = false; clipboardBefore = null; }

                // ---------- Run 1: 30 days + mail.tm, hold at real waiting stage ----------
                RaiseHeroRithmic();
                bool pausedAtMail = await WaitForRithmicAsync(() => RithmicView.UiMode == "running" && RithmicView.CurrentStage == RithmicStage.WaitingActivationEmail && RithmicView.Logs.Any(l => l.Message.Contains("轮询 #2")), 8000);
                RequireRithmic(checks, "hero_mouse_up_really_starts_run1", pausedAtMail && sim.LastOptions != null && sim.LastOptions.TrialDays == 30 && sim.LastOptions.MailProvider == "mail.tm", pausedAtMail ? "paused at WaitingActivationEmail" : "timeout: " + RithmicView.UiMode + "/" + RithmicView.CurrentStage);
                Dictionary<string, object> lightRunning = await TakeRithmicStateAsync("rithmic-light-running", exportDir);
                states.Add(lightRunning);
                RequireRithmic(checks, "running_structure_matches_mock", (string)lightRunning["uiMode"] == "running" && (string)lightRunning["stage"] == "WaitingActivationEmail" && (string)lightRunning["runValue"] == "注册中" && (string)lightRunning["runPill"] == "等待激活邮件" && (string)lightRunning["heroTitle"] == "注册中…" && (bool)lightRunning["spinnerVisible"] && !(bool)lightRunning["playVisible"], (string)lightRunning["runValue"] + " / " + (string)lightRunning["runPill"] + " / " + (string)lightRunning["heroTitle"]);
                RequireRithmic(checks, "running_locks_settings_but_keeps_reset_accessible", !(bool)lightRunning["trialButtonsEnabled"] && !(bool)lightRunning["mailButtonsEnabled"] && (bool)lightRunning["resetEnabled"], "trial/mail disabled; reset enabled for cancel");
                RequireRithmic(checks, "running_has_real_polling_logs_no_success_yet", (int)lightRunning["logCount"] > 10 && ((List<string>)lightRunning["logs"]).Any(m => m.Contains("轮询 #1")) && ((List<string>)lightRunning["logs"]).Any(m => m.Contains("轮询 #2")) && (int)lightRunning["accountCount"] == 0 && !(bool)lightRunning["recordVisible"] && (string)lightRunning["runValue"] != "已完成", (int)lightRunning["logCount"] + " 条，无模拟完成前伪造凭据");
                RequireRithmic(checks, "run1_logs_reflect_real_selection", ((List<string>)lightRunning["logs"]).Any(m => m.Contains("mike.reno@mail.test") && m.Contains("mail.tm")) && ((List<string>)lightRunning["logs"]).Any(m => m.Contains("customer=AMPGlobal（30 天）")), "mail.tm / AMPGlobal / 30 天");

                // Dark mode mid-run must not restart or change the live state.
                ThemeToggleButton.IsChecked = true;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                Dictionary<string, object> darkRunning = await TakeRithmicStateAsync("rithmic-dark-running", exportDir);
                states.Add(darkRunning);
                RequireRithmic(checks, "dark_theme_switches_live_running_palette", _dark && RithmicView.IsDarkTheme && (string)darkRunning["uiMode"] == "running" && (string)darkRunning["stage"] == "WaitingActivationEmail" && (string)darkRunning["heroTitle"] == "注册中…" && (bool)RithmicView.EngineForTest.IsReady && sim.LastOptions.TrialDays == 30, "still waiting activation email");

                // ---------- Existing pages round-trip while registration is live, in dark mode ----------
                RaiseClick(S1AtasButton);
                await Task.Delay(180);
                RequireRithmic(checks, "running_task_survives_navigation_to_atas", ClassicView.Visibility == Visibility.Visible && RithmicView.Visibility == Visibility.Collapsed && RithmicView.UiMode == "running" && RithmicView.CurrentStage == RithmicStage.WaitingActivationEmail && sim.LastOptions.TrialDays == 30 && _dark && VersionPill.Visibility == Visibility.Visible && VersionText.Text == "版本 8.0.16.386" && ReferenceEquals(Resources["HeroBgBrush"], S1AtasButton.Background), "ATAS original page + version restored, task untouched");
                await TakeRithmicStateAsync("01-回归-运行中切回ATAS-暗色", exportDir);
                RaiseClick(S1XButton);
                await Task.Delay(180);
                RequireRithmic(checks, "running_task_survives_navigation_to_atasx", XView.Visibility == Visibility.Visible && ClassicView.Visibility == Visibility.Collapsed && RithmicView.Visibility == Visibility.Collapsed && RithmicView.UiMode == "running" && VersionText.Text == "版本 8.0.17.639" && ReferenceEquals(Resources["HeroBgBrush"], S1XButton.Background) && _dark, "ATASX original page + version, task untouched");
                await TakeRithmicStateAsync("02-回归-运行中切到ATASX-暗色", exportDir);
                RaiseClick(S1AtasButton);
                await Task.Delay(180);
                RequireRithmic(checks, "atasx_to_atas_returns_original_page", ClassicView.Visibility == Visibility.Visible && XView.Visibility == Visibility.Collapsed && VersionText.Text == "版本 8.0.16.386" && _dark, "ATAS restored");
                RaiseClick(S1RithmicButton);
                await Task.Delay(180);
                RequireRithmic(checks, "back_to_rithmic_keeps_running_state_and_dark", RithmicView.Visibility == Visibility.Visible && ClassicView.Visibility == Visibility.Collapsed && XView.Visibility == Visibility.Collapsed && RithmicView.UiMode == "running" && (string)TextOf(RithmicView, "HeroTitleText") == "注册中…" && VersionPill.Visibility == Visibility.Collapsed && RithmicView.IsDarkTheme && ReferenceEquals(Resources["HeroBgBrush"], S1RithmicButton.Background), "live Rithmic page unchanged");

                ThemeToggleButton.IsChecked = false;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(180);
                RequireRithmic(checks, "light_toggle_during_run_keeps_registration_alive", !_dark && !RithmicView.IsDarkTheme && RithmicView.UiMode == "running" && RithmicView.CurrentStage == RithmicStage.WaitingActivationEmail && sim.LastOptions.TrialDays == 30, "running in light");

                // ---------- Release fixture; only the engine's completed event grants credentials ----------
                sim.ReleaseWaitingEmail();
                bool run1Done = await WaitForRithmicAsync(() => RithmicView.UiMode == "success" && !RithmicView.IsRunning && RithmicView.CurrentStage == RithmicStage.Completed && RithmicView.LatestAccount != null && RithmicView.LatestAccount.Password == "Selftest#30d" && RithmicView.Logs.Any(l => l.Message.StartsWith("完成:")), 8000);
                RequireRithmic(checks, "run1_reaches_completed_from_real_engine_event", run1Done && RithmicView.Logs.Any(l => l.Message.StartsWith("完成:")) && RithmicView.Logs.Any(l => l.Message.StartsWith("凭据已归档:")), "timeout=" + !run1Done + " ui=" + RithmicView.UiMode + " stage=" + RithmicView.CurrentStage + " running=" + RithmicView.IsRunning + " latest=" + (RithmicView.LatestAccount == null ? "null" : RithmicView.LatestAccount.Email + "/" + RithmicView.LatestAccount.Password) + " logs=" + String.Join(" || ", RithmicView.Logs.Select(l => l.Message)));
                Dictionary<string, object> lightSuccess = await TakeRithmicStateAsync("rithmic-light-success", exportDir);
                states.Add(lightSuccess);
                RequireRithmic(checks, "success_structure_matches_mock", (string)lightSuccess["uiMode"] == "success" && (string)lightSuccess["runValue"] == "已完成" && (string)lightSuccess["runPill"] == "注册成功" && (string)lightSuccess["heroTitle"] == "再次注册" && (bool)lightSuccess["playVisible"] && !(bool)lightSuccess["spinnerVisible"] && (bool)lightSuccess["trialButtonsEnabled"] && (bool)lightSuccess["recordVisible"] && !(bool)lightSuccess["emptyVisible"], (string)lightSuccess["runValue"] + " / " + (string)lightSuccess["runPill"] + " / " + (string)lightSuccess["heroTitle"]);
                RequireRithmic(checks, "success_shows_actual_mail_password_trial_tags", (string)lightSuccess["recordEmail"] == "mike.reno@mail.test" && (int)lightSuccess["recordPasswordLength"] == 12 && TextOf(RithmicView, "RecordPasswordText") == "Selftest#30d" && (string)lightSuccess["recordTrialTag"] == "30 天 · AMPGlobal" && ((string)lightSuccess["recordStatusTag"]).Contains("已激活") && (string)lightSuccess["recordAgreementTag"] == "已签署 3 份协议", (string)lightSuccess["recordEmail"] + " / " + (string)lightSuccess["recordTrialTag"] + " / " + (string)lightSuccess["recordAgreementTag"]);
                RequireRithmic(checks, "success_account_count_and_archive_file", RithmicView.Accounts.Count == 1 && (string)lightSuccess["accountCountText"] == "1 条" && File.Exists(RithmicView.AccountArchivePath), RithmicView.AccountArchivePath);
                string archiveText = File.ReadAllText(RithmicView.AccountArchivePath);
                using (JsonDocument archiveDoc = JsonDocument.Parse(archiveText))
                {
                    RequireRithmic(checks, "archive_is_valid_json_with_fixture_credentials", archiveDoc.RootElement.ValueKind == JsonValueKind.Array && archiveDoc.RootElement.GetArrayLength() == 1 && archiveText.Contains("mike.reno@mail.test") && archiveText.Contains("Selftest#30d") && archiveText.Contains("mail.tm"), "temp accounts.json (fixture only)");
                }

                // ---------- Real clipboard buttons ----------
                RaiseClick(RithmicView.CopyEmailButton);
                await Task.Delay(220);
                clipboardTouched = true;
                string copiedEmail = "";
                try { copiedEmail = Clipboard.GetText(); } catch { }
                RequireRithmic(checks, "copy_email_writes_actual_clipboard", copiedEmail == "mike.reno@mail.test" && TextOf(RithmicView, "CopyEmailLabel") == "已复制" && RithmicView.Logs.Any(l => l.Message == "已复制邮箱到剪贴板"), copiedEmail == "mike.reno@mail.test" ? "clipboard equals generated fixture email" : "clipboard mismatch");
                await Task.Delay(1650);
                RequireRithmic(checks, "copy_email_feedback_restores", TextOf(RithmicView, "CopyEmailLabel") == "复制" && RithmicView.UiMode == "success", TextOf(RithmicView, "CopyEmailLabel"));
                RaiseClick(RithmicView.CopyPasswordButton);
                await Task.Delay(220);
                string copiedPassword = "";
                try { copiedPassword = Clipboard.GetText(); } catch { }
                RequireRithmic(checks, "copy_password_writes_actual_clipboard", copiedPassword == "Selftest#30d" && TextOf(RithmicView, "CopyPasswordLabel") == "已复制" && RithmicView.Logs.Any(l => l.Message == "已复制密码到剪贴板"), copiedPassword == "Selftest#30d" ? "clipboard equals generated fixture password" : "clipboard mismatch");
                await Task.Delay(1650);
                RequireRithmic(checks, "copy_password_feedback_restores", TextOf(RithmicView, "CopyPasswordLabel") == "复制" && RithmicView.UiMode == "success", TextOf(RithmicView, "CopyPasswordLabel"));

                // ---------- Dark success ----------
                ThemeToggleButton.IsChecked = true;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                Dictionary<string, object> darkSuccess = await TakeRithmicStateAsync("rithmic-dark-success", exportDir);
                states.Add(darkSuccess);
                RequireRithmic(checks, "dark_theme_applies_to_completed_palette_without_changing_data", _dark && RithmicView.IsDarkTheme && (string)darkSuccess["uiMode"] == "success" && (string)darkSuccess["recordEmail"] == "mike.reno@mail.test" && (string)darkSuccess["rBody"] == rDarkIdle && (string)darkSuccess["rBody"] != rLightIdle, "dark success shows same real completed data");

                // ---------- Reset: modal cancel then confirmed reset, archive not deleted ----------
                RaiseClick(RithmicView.ResetButton);
                await Task.Delay(120);
                RequireRithmic(checks, "reset_requires_confirmation_modal", RithmicView.ConfirmationOpen && RithmicView.UiMode == "success" && sim.ResetCount == 0 && ((string)TextOf(RithmicView, "ResetConfirmTitle")).Contains("确认清空"), TextOf(RithmicView, "ResetConfirmTitle"));
                states.Add(await TakeRithmicStateAsync("rithmic-dark-success-confirm", exportDir));
                RaiseClick(RithmicView.ResetCancelButton);
                await Task.Delay(120);
                RequireRithmic(checks, "reset_cancel_keeps_completed_state_and_account", !RithmicView.ConfirmationOpen && RithmicView.UiMode == "success" && RithmicView.Accounts.Count == 1 && LatestCredentialStill(RithmicView, "mike.reno@mail.test") && sim.ResetCount == 0, "cancel has no destructive effect");
                RaiseClick(RithmicView.ResetButton);
                await Task.Delay(100);
                RequireRithmic(checks, "reset_modal_can_reopen", RithmicView.ConfirmationOpen && RithmicView.ResetConfirmButton.IsEnabled, "confirm button enabled");
                RaiseClick(RithmicView.ResetConfirmButton);
                bool reset1 = await WaitForRithmicAsync(() => !RithmicView.IsResetting && sim.ResetCount == 1 && RithmicView.UiMode == "idle" && RithmicView.CurrentStage == RithmicStage.Ready, 5000);
                RequireRithmic(checks, "confirm_reset_clears_session_and_rebuilds_isolated_mailbox", reset1 && RithmicView.Accounts.Count == 0 && RithmicView.LatestAccount == null && RithmicView.Logs.Count == 2 && RithmicView.Logs.All(l => l.Message.Contains("隔离")) && !RithmicView.ConfirmationOpen && (string)TextOf(RithmicView, "RunValueText") == "待命" && (string)TextOf(RithmicView, "HeroTitleText") == "开始注册" && RithmicView.RecordItem.Visibility == Visibility.Collapsed && RithmicView.RecordEmptyState.Visibility == Visibility.Visible, reset1 ? "2 reset logs only" : "timeout");
                RequireRithmic(checks, "reset_keeps_dark_theme_and_does_not_delete_disk_archive", _dark && RithmicView.IsDarkTheme && File.Exists(RithmicView.AccountArchivePath) && File.ReadAllText(RithmicView.AccountArchivePath).Contains("mike.reno@mail.test"), "theme + archived history preserved");
                states.Add(await TakeRithmicStateAsync("rithmic-dark-idle-after-reset", exportDir));

                ThemeToggleButton.IsChecked = false;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                RequireRithmic(checks, "light_roundtrip_after_reset", !_dark && !RithmicView.IsDarkTheme && RithmicView.UiMode == "idle" && TextOf(RithmicView, "RunValueText") == "待命", "light idle");

                // ---------- Run 2: the other real option path, 14 days + tempmail.plus; accounts append ----------
                RaiseClick(RithmicView.Trial14Button);
                RaiseClick(RithmicView.MailPlusButton);
                await Task.Delay(80);
                RequireRithmic(checks, "run2_options_selected", RithmicView.SelectedTrial == "14 天" && RithmicView.SelectedMailProvider == "tempmail.plus", "14 天 / tempmail.plus");
                RaiseHeroRithmic();
                bool paused2 = await WaitForRithmicAsync(() => RithmicView.UiMode == "running" && RithmicView.CurrentStage == RithmicStage.WaitingActivationEmail && RithmicView.Logs.Any(l => l.Message.Contains("轮询 #2")), 8000);
                RequireRithmic(checks, "run2_passes_selected_14d_tempmail_plus_to_engine", paused2 && sim.LastOptions.TrialDays == 14 && sim.LastOptions.MailProvider == "tempmail.plus" && RithmicView.Logs.Any(l => l.Message.Contains("luna.le@mail.test") && l.Message.Contains("tempmail.plus")) && RithmicView.Logs.Any(l => l.Message.Contains("customer=Bulenox（14 天）")), paused2 ? "engine got 14 days / tempmail.plus" : "timeout");
                RequireRithmic(checks, "run2_waiting_ui_reflects_second_options", TextOf(RithmicView, "RunValueText") == "注册中" && TextOf(RithmicView, "TrialValueText") == "14 天" && TextOf(RithmicView, "TrialBrokerText") == "Bulenox" && TextOf(RithmicView, "HeroTitleText") == "注册中…", "running with 14 天 / Bulenox");
                sim.ReleaseWaitingEmail();
                bool run2Done = await WaitForRithmicAsync(() => RithmicView.UiMode == "success" && !RithmicView.IsRunning && RithmicView.Accounts.Count == 1 && RithmicView.LatestAccount != null && RithmicView.LatestAccount.Email == "luna.le@mail.test" && RithmicView.Logs.Any(l => l.Message.StartsWith("完成:")), 8000);
                RequireRithmic(checks, "run2_completes_after_reset_with_new_options", run2Done && (string)TextOf(RithmicView, "RecordEmailText") == "luna.le@mail.test" && TextOf(RithmicView, "RecordPasswordText") == "Selftest#14d" && TextOf(RithmicView, "RecordTrialTag") == "14 天 · Bulenox" && TextOf(RithmicView, "AccountCountText") == "1 条" && RithmicView.Accounts[0].Email == "luna.le@mail.test" && RithmicView.Accounts[0].MailProvider == "tempmail.plus", !run2Done ? "timeout" : RithmicView.UiMode + " / " + TextOf(RithmicView, "RecordEmailText") + " / " + TextOf(RithmicView, "RecordTrialTag"));
                states.Add(await TakeRithmicStateAsync("rithmic-light-success-14d", exportDir));
                using (JsonDocument archiveDoc2 = JsonDocument.Parse(File.ReadAllText(RithmicView.AccountArchivePath)))
                {
                    string all = File.ReadAllText(RithmicView.AccountArchivePath);
                    RequireRithmic(checks, "reset_clears_in_memory_only_while_disk_archive_appends_second_fixture", RithmicView.Accounts.Count == 1 && archiveDoc2.RootElement.GetArrayLength() == 2 && all.Contains("luna.le@mail.test") && all.Contains("Selftest#14d") && all.Contains("tempmail.plus") && all.Contains("mike.reno@mail.test") && File.ReadAllText(RithmicView.AccountArchivePath).IndexOf("luna.le@mail.test") < File.ReadAllText(RithmicView.AccountArchivePath).IndexOf("mike.reno@mail.test"), "session 1 record; on-disk newest-first 2 archived fixture accounts");
                }
                ThemeToggleButton.IsChecked = true;
                RaiseClick(ThemeToggleButton);
                await Task.Delay(170);
                Dictionary<string, object> darkSuccess14 = await TakeRithmicStateAsync("rithmic-dark-success-14d", exportDir);
                states.Add(darkSuccess14);
                RequireRithmic(checks, "dark_theme_applies_to_second_completed_trial", _dark && RithmicView.IsDarkTheme && (string)darkSuccess14["uiMode"] == "success" && (string)darkSuccess14["recordTrialTag"] == "14 天 · Bulenox" && (string)darkSuccess14["recordEmail"] == "luna.le@mail.test", "dark 14 天 success");

                // ---------- Run 3: cancel an actually live run through reset confirmation ----------
                RaiseHeroRithmic();
                bool paused3 = await WaitForRithmicAsync(() => RithmicView.UiMode == "running" && RithmicView.CurrentStage == RithmicStage.WaitingActivationEmail && RithmicView.Logs.Any(l => l.Message.Contains("轮询 #2")), 8000);
                RequireRithmic(checks, "rerun_from_completed_starts_new_live_task", paused3 && sim.LastOptions.TrialDays == 14 && RithmicView.Logs.Any(l => l.Message.Contains("轮询 #2")) && RithmicView.IsRunning, paused3 ? "third run waiting" : "timeout");
                RaiseClick(RithmicView.ResetButton);
                await Task.Delay(130);
                RequireRithmic(checks, "reset_while_running_shows_cancel_confirmation", RithmicView.ConfirmationOpen && TextOf(RithmicView, "ResetConfirmTitle").Contains("确认取消") && TextOf(RithmicView, "ResetConfirmMessage").Contains("当前注册任务将被取消") && RithmicView.UiMode == "running", TextOf(RithmicView, "ResetConfirmTitle"));
                states.Add(await TakeRithmicStateAsync("rithmic-dark-running-confirm-cancel", exportDir));
                RaiseClick(RithmicView.ResetConfirmButton);
                bool reset2 = await WaitForRithmicAsync(() => !RithmicView.IsResetting && sim.ResetCount == 2 && RithmicView.UiMode == "idle" && RithmicView.CurrentStage == RithmicStage.Ready && !RithmicView.IsRunning, 5000);
                await Task.Delay(550);
                RequireRithmic(checks, "confirm_during_run_cancels_awaits_and_resets_without_late_logs", reset2 && RithmicView.Accounts.Count == 0 && RithmicView.LatestAccount == null && RithmicView.Logs.Count == 2 && RithmicView.Logs.All(l => l.Message.Contains("隔离")) && RithmicView.UiMode == "idle" && (string)TextOf(RithmicView, "RunValueText") == "待命" && RithmicView.RecordItem.Visibility == Visibility.Collapsed && RithmicView.RecordEmptyState.Visibility == Visibility.Visible && RithmicView.IsDarkTheme, reset2 ? "cancelled, reset, only 2 reset logs after 550ms settle" : "timeout");
                RequireRithmic(checks, "cancelled_run_never_grants_or_persists_credentials", RithmicView.Accounts.Count == 0 && !RithmicView.Logs.Any(l => l.Message.Contains("收到激活邮件") || l.Message.Contains("模拟激活成功") || l.Message.StartsWith("完成:")) && File.ReadAllText(RithmicView.AccountArchivePath).Split(new[] { "\"Email\"" }, StringSplitOptions.None).Length - 1 == 2, "no activation events; disk archive still only two earlier completed fixtures");
                states.Add(await TakeRithmicStateAsync("rithmic-dark-idle-after-cancelled-run", exportDir));

                report["checks"] = checks;
                report["states"] = states;
                int passed = 0;
                foreach (Dictionary<string, object> c in checks) if ((bool)c["passed"]) passed++;
                report["passed"] = passed;
                report["total"] = checks.Count;
                report["ok"] = passed == checks.Count;
            }
            catch (Exception ex)
            {
                report["ok"] = false;
                report["error"] = ex.ToString();
                report["checks"] = checks;
                report["states"] = states;
            }
            finally
            {
                if (clipboardTouched && clipboardHadText && clipboardBefore != null)
                {
                    try { Clipboard.SetText(clipboardBefore); } catch { }
                }
            }

            if (!String.IsNullOrWhiteSpace(reportPath))
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(reportPath));
                if (!String.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new System.Text.UTF8Encoding(false));
            }
        }

        private static bool LatestCredentialStill(Views.RithmicView view, string expectedEmail)
        {
            return view.LatestAccount != null && view.LatestAccount.Email == expectedEmail && TextOf(view, "RecordEmailText") == expectedEmail;
        }
    }
}
