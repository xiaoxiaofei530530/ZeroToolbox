using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using AtasToolbox.Classic;
using ActivityKind = AtasToolbox.Classic.ActivityKind;

namespace AtasToolbox.Views
{
    public partial class ClassicLauncherView : UserControl
    {
        private readonly ClassicLauncherBackend _backend;
        private readonly DispatcherTimer _timer;
        private readonly List<ActivityItem> _activities = new List<ActivityItem>();
        private readonly string _initializationError;

        private bool _dark;
        private bool _autoEnabled = true;
        private bool _editingPath;
        private bool _busy;
        private bool _rollbackBusy;
        private bool _closing;
        private bool _startupLogged;
        private RuntimePhase _runPhase = RuntimePhase.Idle;
        private LoginPhase _loginPhase = LoginPhase.Idle;
        private PathPhase _pathPhase = PathPhase.ManualPending;
        private string _selectedDir;
        private string _pathNote;
        private int _observedPid = -1;
        private CancellationTokenSource _operationCts;

        public ClassicLauncherView() : this(null) { }

        // Optional dependency injection for isolated verification.
        // The shipped App.xaml calls MainWindow(), which always uses the real backend.
        public ClassicLauncherView(ClassicLauncherBackend backend)
        {
            InitializeComponent();
            try
            {
                LauncherLog.Initialize();
                _backend = backend ?? new ClassicLauncherBackend();
                LauncherLog.Write("ui", "window_created embedded_components_verified=true version=" + ClassicLauncherBackend.LauncherVersion + " layout=bento-islands w=1160 h=780 card=1120x740 radius=32 light_default=true");
            }
            catch (Exception ex)
            {
                _initializationError = "启动器初始化失败：" + ex.Message;
                try { LauncherLog.Write("ui", "init_failed " + ex); } catch { }
            }
            _timer = new DispatcherTimer(DispatcherPriority.Background);
            _timer.Interval = TimeSpan.FromMilliseconds(700);
            _timer.Tick += Timer_Tick;
            ApplyTheme();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _timer.Start();
            if (_initializationError != null)
            {
                SetRun(RuntimePhase.Failed, "初始化失败", "组件校验失败", _initializationError);
                StartButton.IsEnabled = false;
                RollbackButton.IsEnabled = false;
                RenderActivities();
                return;
            }
            DetectAutomatic("startup");
            AddActivity(new ActivityItem(DateTime.Now, "就绪", "启动器已就绪，等待您的操作。", ActivityKind.Ready));
            if (!_startupLogged)
            {
                _startupLogged = true;
                LauncherLog.Write("ui", "ui_started light_default=true auto_detect=true window=" + ActualWidth.ToString("0.##", CultureInfo.InvariantCulture) + "x" + ActualHeight.ToString("0.##", CultureInfo.InvariantCulture));
            }
            Timer_Tick(null, EventArgs.Empty);
        }

        public void HandleHostClosing()
        {
            _closing = true;
            _timer.Stop();
            try
            {
                if (_operationCts != null) _operationCts.Cancel();
                LauncherLog.Write("ui", "window_closed busy=" + _busy.ToString().ToLowerInvariant());
            }
            catch { }
        }

        private void ApplyTheme()
        {
            // Each launcher owns an independent palette dictionary.  The host sends
            // its light/dark choice to both pages on every theme change.
            ThemeManager.Apply(Resources, _dark, _runPhase, _pathPhase, _loginPhase);
            RenderActivities();
        }

        public bool IsDarkTheme { get { return _dark; } }

        public void SetDarkTheme(bool dark)
        {
            _dark = dark;
            ApplyTheme();
        }
        private void RenderPath()
        {
            ApplyTheme();
            PathDisplay.Visibility = _editingPath ? Visibility.Hidden : Visibility.Visible;
            PathEditor.Visibility = _editingPath ? Visibility.Visible : Visibility.Collapsed;
            ManualEditLabel.Text = _editingPath ? "确认" : "手动修改";
            ToolTipService.SetToolTip(ManualEditButton, _editingPath ? "确认输入的安装路径（Enter）" : "手动修改安装路径");

            PathGlyphCheck.Visibility = Visibility.Collapsed;
            PathGlyphManual.Visibility = Visibility.Collapsed;
            PathGlyphError.Visibility = Visibility.Collapsed;
            PathDisplay.ClearValue(TextBlock.ForegroundProperty);
            PathDisplay.ToolTip = null;

            switch (_pathPhase)
            {
                case PathPhase.AutoSuccess:
                    PathGlyphCheck.Visibility = Visibility.Visible;
                    PathStatusText.Text = "已检测";
                    PathDisplay.Text = _selectedDir ?? "";
                    PathDisplay.ToolTip = _selectedDir;
                    PathDisplay.SetResourceReference(TextBlock.ForegroundProperty, "PathValueFg");
                    break;
                case PathPhase.AutoFailed:
                    PathGlyphError.Visibility = Visibility.Visible;
                    PathStatusText.Text = "未找到";
                    PathDisplay.Text = "未检测到 ATAS 经典版，请手动指定安装目录。";
                    PathDisplay.ToolTip = "未检测到 ATAS 经典版。请点击「手动修改」输入路径，或点击「浏览 / 选择目录」定位安装文件夹。";
                    PathDisplay.SetResourceReference(TextBlock.ForegroundProperty, "PathPlaceholderFg");
                    break;
                case PathPhase.ManualSpecified:
                    PathGlyphManual.Visibility = Visibility.Visible;
                    PathStatusText.Text = "手动指定";
                    PathDisplay.Text = _selectedDir ?? "";
                    PathDisplay.ToolTip = _selectedDir;
                    PathDisplay.SetResourceReference(TextBlock.ForegroundProperty, "PathValueFg");
                    break;
                case PathPhase.ManualInvalid:
                    PathGlyphError.Visibility = Visibility.Visible;
                    PathStatusText.Text = "路径无效";
                    PathDisplay.Text = String.IsNullOrWhiteSpace(_pathNote) ? "未输入安装路径" : _pathNote;
                    PathDisplay.ToolTip = _pathNote;
                    PathDisplay.SetResourceReference(TextBlock.ForegroundProperty, "PathPlaceholderFg");
                    break;
                default:
                    if (_editingPath)
                    {
                        PathGlyphManual.Visibility = Visibility.Visible;
                        PathStatusText.Text = "输入路径";
                        PathDisplay.Text = _selectedDir ?? "";
                    }
                    else
                    {
                        PathGlyphManual.Visibility = Visibility.Visible;
                        PathStatusText.Text = String.IsNullOrWhiteSpace(_selectedDir) ? "待选择" : "已暂停";
                        PathDisplay.Text = String.IsNullOrWhiteSpace(_selectedDir) ? "自动检测已暂停，请手动修改或浏览选择安装目录。" : _selectedDir;
                        PathDisplay.SetResourceReference(TextBlock.ForegroundProperty, String.IsNullOrWhiteSpace(_selectedDir) ? "PathPlaceholderFg" : "PathValueFg");
                    }
                    break;
            }

            AutoSwitchButton.IsChecked = _autoEnabled;
            AutoSwitchButton.ApplyTemplate();
            TranslateTransform autoThumb = AutoSwitchButton.Template.FindName("AutoThumbTransform", AutoSwitchButton) as TranslateTransform;
            if (autoThumb != null) autoThumb.X = _autoEnabled ? 0 : -18;
            if (_autoEnabled)
                AutoHintText.Text = "自动检测已开启，优先识别正在运行的经典版实例。";
            else if (_editingPath)
                AutoHintText.Text = "正在手动输入安装路径：Enter 确认，Esc 取消。";
            else if (String.IsNullOrWhiteSpace(_selectedDir))
                AutoHintText.Text = "自动检测已暂停，请手动修改或浏览选择目录。";
            else
                AutoHintText.Text = "自动检测已暂停，已保留当前目录；可手动修改或重新开启自动检测。";
        }

        private void SetRun(RuntimePhase phase, string value, string pill, string sub, bool render = true)
        {
            _runPhase = phase;
            RunValueText.Text = value;
            RunPillText.Text = pill;
            RunSubText.Text = sub;
            if (phase != RuntimePhase.Starting) RunIconRotate.Angle = 0;
            if (render) ApplyTheme();
        }

        private void SetLogin(LoginPhase phase, string value, string sub, bool render = true)
        {
            _loginPhase = phase;
            LoginValueText.Text = value;
            LoginSubText.Text = sub;
            // Live / Ultra 始终展示为版本权益标识；亮色与状态文案只反映当前登录阶段。
            TierRow.Visibility = Visibility.Visible;
            if (render) ApplyTheme();
        }

        private void DetectAutomatic(string reason)
        {
            if (_backend == null || !_autoEnabled) return;
            DetectionResult d = _backend.DetectClassic();
            if (d != null && d.Found && !String.IsNullOrWhiteSpace(d.Path))
            {
                string changed = String.Equals(_selectedDir, d.Path, StringComparison.OrdinalIgnoreCase) ? "unchanged" : "changed";
                _selectedDir = d.Path;
                _pathNote = null;
                _pathPhase = PathPhase.AutoSuccess;
                if (reason != "tick" || changed == "changed")
                    LauncherLog.Write("ui", "ui_path_detected reason=" + reason + " source=" + (d.Source ?? "") + " changed=" + changed);
            }
            else
            {
                _selectedDir = null;
                _pathNote = null;
                _pathPhase = PathPhase.AutoFailed;
                LauncherLog.Write("ui", "ui_path_not_found reason=" + reason);
            }
            RenderPath();
        }

        private bool HasUsableTarget()
        {
            return (_pathPhase == PathPhase.AutoSuccess || _pathPhase == PathPhase.ManualSpecified)
                && !String.IsNullOrWhiteSpace(_selectedDir)
                && Directory.Exists(_selectedDir);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Title-bar controls must receive their own clicks; never start a drag from a button.
            DependencyObject origin = e.OriginalSource as DependencyObject;
            while (origin != null)
            {
                if (origin is System.Windows.Controls.Primitives.ButtonBase) return;
                origin = VisualTreeHelper.GetParent(origin);
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                // A double click deliberately does not maximize this compact window.
                try { Window host = Window.GetWindow(this); if (host != null) host.DragMove(); } catch { }
            }
        }

        private void MinButton_Click(object sender, RoutedEventArgs e)
        {
            Window host = Window.GetWindow(this);
            if (host != null) host.WindowState = WindowState.Minimized;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Window host = Window.GetWindow(this);
            if (host != null) host.Close();
        }

        private void AutoSwitchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_backend == null) return;
            if (_busy)
            {
                AutoSwitchButton.IsChecked = _autoEnabled;
                return;
            }
            bool requested = AutoSwitchButton.IsChecked == true;
            if (requested)
            {
                _autoEnabled = true;
                _editingPath = false;
                PathEditor.Visibility = Visibility.Collapsed;
                _pathNote = null;
                LauncherLog.Write("ui", "auto_detect_on");
                DetectAutomatic("toggle");
                return;
            }

            _autoEnabled = false;
            _editingPath = false;
            PathEditor.Visibility = Visibility.Collapsed;
            _pathNote = null;
            if (HasUsableTarget())
            {
                _pathPhase = PathPhase.ManualSpecified;
            }
            else
            {
                _pathPhase = PathPhase.ManualPending;
                _selectedDir = null;
            }
            LauncherLog.Write("ui", "auto_detect_off manual_edit_available=true");
            RenderPath();
        }

        private void ManualEditButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_editingPath)
            {
                CommitManualEdit();
                return;
            }
            _autoEnabled = false;
            _editingPath = true;
            _pathNote = null;
            _pathPhase = PathPhase.ManualPending;
            PathEditor.Text = _selectedDir ?? "";
            RenderPath();
            PathEditor.Focus();
            PathEditor.SelectAll();
            LauncherLog.Write("ui", "manual_edit_begin initial=" + (_selectedDir ?? "<empty>"));
        }

        private void PathEditor_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitManualEdit();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelManualEdit();
            }
        }

        private void CancelManualEdit()
        {
            if (!_editingPath) return;
            _editingPath = false;
            PathEditor.Visibility = Visibility.Collapsed;
            _pathNote = null;
            _autoEnabled = false;
            if (!String.IsNullOrWhiteSpace(_selectedDir) && Directory.Exists(_selectedDir))
                _pathPhase = PathPhase.ManualSpecified;
            else
            {
                _pathPhase = PathPhase.ManualPending;
                _selectedDir = null;
            }
            RenderPath();
            LauncherLog.Write("ui", "manual_edit_cancelled");
        }

        private void CommitManualEdit()
        {
            if (!_editingPath) return;
            string raw = (PathEditor.Text ?? "").Trim();
            _editingPath = false;
            _autoEnabled = false;
            ApplyManualCandidate(raw, "typed");
        }

        private void ApplyManualCandidate(string raw, string source)
        {
            string normalized;
            string reason;
            raw = (raw ?? "").Trim();
            if (_backend.IsUsableManualDirectory(raw, out normalized, out reason))
            {
                _selectedDir = normalized;
                _pathPhase = PathPhase.ManualSpecified;
                _pathNote = null;
                LauncherLog.Write("ui", "manual_path_accepted source=" + source + " target=" + normalized);
            }
            else
            {
                string friendly = ManualReasonText(reason);
                _selectedDir = null;
                _pathNote = String.IsNullOrWhiteSpace(raw) ? "未输入安装路径" : raw;
                _pathPhase = PathPhase.ManualInvalid;
                PathEditor.ToolTip = friendly;
                LauncherLog.Write("ui", "manual_path_rejected source=" + source + " reason=" + (reason ?? "") + " target=" + raw);
            }
            RenderPath();
        }

        private static string ManualReasonText(string reason)
        {
            switch (reason)
            {
                case "empty": return "请输入 ATAS 经典版的完整安装目录。";
                case "invalid-path-syntax": return "路径格式无效，请检查盘符和字符后重试。";
                case "directory-missing": return "该目录不存在，请检查路径是否正确。";
                case "classic-exe-missing": return "该目录中没有 OFT.Platform.exe，请选择 ATAS 经典版安装目录。";
                default: return "无法使用该目录，请检查后重试。";
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _backend == null) return;
            _editingPath = false;
            PathEditor.Visibility = Visibility.Collapsed;
            OpenFolderDialog dialog = new OpenFolderDialog();
            dialog.Title = "选择 ATAS 经典版安装目录（包含 OFT.Platform.exe）";
            dialog.Multiselect = false;
            if (!String.IsNullOrWhiteSpace(_selectedDir) && Directory.Exists(_selectedDir))
            {
                try { dialog.InitialDirectory = _selectedDir; } catch { }
            }
            bool? picked = null;
            try { picked = dialog.ShowDialog(Window.GetWindow(this)); }
            catch (Exception ex)
            {
                LauncherLog.Write("ui", "browse_dialog_failed " + ex.Message);
                return;
            }
            if (picked != true) { RenderPath(); return; }
            _autoEnabled = false;
            ApplyManualCandidate(dialog.FolderName, "browse");
        }

        private void AddActivity(ActivityItem item)
        {
            _activities.Add(item);
            while (_activities.Count > 5) _activities.RemoveAt(0);
            RenderActivities();
        }

        private void RenderActivities()
        {
            if (LogRows == null) return;
            LogRows.Children.Clear();
            if (LogCountText != null) LogCountText.Text = _activities.Count + " 条";
            if (_activities.Count == 0)
            {
                Grid waiting = new Grid { Height = 31, Margin = new Thickness(0, 0, 0, 3) };
                TextBlock w = new TextBlock { Text = "日志将在这里实时更新。", FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center };
                w.SetResourceReference(TextBlock.ForegroundProperty, "LogWaitFg");
                waiting.Children.Add(w);
                LogRows.Children.Add(waiting);
                return;
            }
            foreach (ActivityItem item in _activities)
            {
                Grid row = new Grid { Height = 31, Margin = new Thickness(0, 0, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(61) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                TextBlock time = new TextBlock
                {
                    Text = item.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                time.SetResourceReference(TextBlock.ForegroundProperty, "LogTimeFg");
                Grid.SetColumn(time, 0);
                row.Children.Add(time);

                string kindName = item.Kind.ToString();
                Border pill = new Border
                {
                    Height = 25,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 0, 8, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                pill.SetResourceReference(Border.BackgroundProperty, "Tag" + kindName + "Bg");
                TextBlock tag = new TextBlock
                {
                    Text = item.Tag,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                tag.SetResourceReference(TextBlock.ForegroundProperty, "Tag" + kindName + "Fg");
                pill.Child = tag;
                Grid.SetColumn(pill, 1);
                row.Children.Add(pill);

                TextBlock message = new TextBlock
                {
                    Text = item.Text,
                    FontSize = 14.5,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = item.Text
                };
                message.SetResourceReference(TextBlock.ForegroundProperty, "LogRowFg");
                Grid.SetColumn(message, 2);
                row.Children.Add(message);
                LogRows.Children.Add(row);
            }
        }

        private void StartButton_Click(object sender, RoutedEventArgs e)
        {
            if (_backend == null || _busy) return;
            if (_editingPath) CommitManualEdit();
            if (!HasUsableTarget())
            {
                string error = _pathPhase == PathPhase.ManualInvalid ? "当前安装路径无效，请修正后再启动。" : "尚未指定 ATAS 经典版安装目录，请点「手动修改」或「浏览 / 选择目录」。";
                _activities.Clear();
                SetRun(RuntimePhase.Failed, "无法启动", "需要路径", error);
                SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
                AddActivity(new ActivityItem(DateTime.Now, "路径", error, ActivityKind.Error));
                LauncherLog.Write("ui", "start_blocked invalid_target");
                return;
            }

            string target = _selectedDir;
            _busy = true;
            _rollbackBusy = false;
            SetBusyUi(true);
            _activities.Clear();
            SetRun(RuntimePhase.Starting, "正在启动", "准备中", "正在检查组件并准备启动 ATAS 经典版…");
            SetLogin(LoginPhase.Idle, "等待登录", "ATAS 启动后将停留在登录界面，请您手动输入账号、密码并选择工作区。");
            RenderActivities();
            LauncherLog.Write("ui", "start_click target=" + target + " auto=" + _autoEnabled.ToString().ToLowerInvariant());
            try { if (_operationCts != null) _operationCts.Cancel(); } catch { }
            _operationCts = new CancellationTokenSource();
            CancellationToken token = _operationCts.Token;
            Task.Run(() =>
            {
                OperationResult r = null;
                try { r = _backend.Launch(target, HandleBackendEvent, token); }
                catch (Exception ex) { LauncherLog.Write("ui", "launch_exception " + ex.Message); }
                if (!_closing)
                {
                    Dispatcher.BeginInvoke(new Action(() => FinishLaunch(r)));
                }
            });
        }

        private void SetBusyUi(bool busy)
        {
            StartButton.IsEnabled = !busy;
            RollbackButton.IsEnabled = !busy;
            BrowseButton.IsEnabled = !busy;
            ManualEditButton.IsEnabled = !busy;
            AutoSwitchButton.IsEnabled = !busy;
        }

        private void HandleBackendEvent(LauncherEvent ev)
        {
            if (ev == null || _closing || Dispatcher.HasShutdownStarted) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<LauncherEvent>(HandleBackendEvent), ev);
                return;
            }
            ActivityKind displayKind = ev.Kind;
            if (displayKind == ActivityKind.Start) displayKind = ActivityKind.Note;
            // "就绪" is the post-deploy milestone; blue reads as in-progress in the short log.
            if ((ev.Code == "components_valid" || ev.Code == "deploy_success") && displayKind == ActivityKind.Ready)
                displayKind = ActivityKind.Note;
            AddActivity(new ActivityItem(DateTime.Now, ev.Tag, ev.Text, displayKind));

            switch (ev.Code)
            {
                case "launch_begin":
                    SetRun(RuntimePhase.Starting, "正在启动", "准备启动", "正在检查组件并准备启动 ATAS 经典版…");
                    SetLogin(LoginPhase.Idle, "等待登录", "ATAS 启动后将停留在登录界面，请您手动输入账号、密码并选择工作区。");
                    break;
                case "already_running":
                    SetRun(RuntimePhase.Success, "运行中", "实例复用", "已定位到正在运行的 ATAS，并切换到现有窗口。");
                    break;
                case "components_valid":
                    SetRun(RuntimePhase.Starting, "正在启动", "组件就绪", "核心组件完整，正在唤起 ATAS 经典版…");
                    break;
                case "deploy_begin":
                    SetRun(RuntimePhase.Starting, "正在启动", "自动部署", "首次运行或组件需要修复，正在备份并部署…");
                    break;
                case "deploy_success":
                    SetRun(RuntimePhase.Starting, "正在启动", "组件就绪", "解锁组件已部署，正在唤起 ATAS 经典版…");
                    break;
                case "hook_ready":
                    SetRun(RuntimePhase.WaitingLogin, "运行中", "待登录", "请前往 ATAS 登录窗口手动登录。");
                    SetLogin(LoginPhase.WaitingUser, "待登录", "请手动输入账号、密码并选择工作区。");
                    break;
                case "manual_login_waiting":
                    SetRun(RuntimePhase.WaitingLogin, "运行中", "待登录", "请前往 ATAS 登录窗口手动登录。");
                    SetLogin(LoginPhase.WaitingUser, "待登录", "请手动输入账号、密码并选择工作区。");
                    break;
                case "update_blocked":
                    // A neutral dismissible notice in the activity feed; do not reset
                    // a running/waiting state or claim that login succeeded.
                    break;
                case "auth_rewritten":
                    SetRun(RuntimePhase.WaitingLogin, "运行中", "待登录", "授权已确认，正在进入 ATAS 主界面；若仍在登录界面，请手动完成登录。");
                    SetLogin(LoginPhase.Authenticating, "授权确认", "手动登录已获响应，Live · Ultra 授权已就绪。");
                    break;
                case "login_success":
                    SetRun(RuntimePhase.Starting, "正在启动", "进入界面", "您的手动登录已成功，正在等待 ATAS 主窗口就绪…");
                    SetLogin(LoginPhase.Authenticated, "已登录", "手动登录成功，正在进入 ATAS 主界面…");
                    break;
                case "success":
                    SetRun(RuntimePhase.Success, "运行中", "运行稳定", "ATAS 经典版 8.0.16.386 已就绪，可以开始使用。");
                    SetLogin(LoginPhase.Authenticated, "已登录", "您已手动登录，Live · Ultra 授权已生效。");
                    break;
                case "rollback_begin":
                    _runPhase = RuntimePhase.Idle;
                    RunValueText.Text = "未运行";
                    RunPillText.Text = "回滚中";
                    RunSubText.Text = "正在恢复官方授权配置，请稍候…";
                    SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
                    break;
                case "rollback_success":
                    SetRun(RuntimePhase.Idle, "未运行", "等待启动", "回滚已完成，官方授权配置已恢复；历史备份与安装脚本已保留。");
                    SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
                    RunIconRotate.Angle = 0;
                    break;
                case "error":
                    if (_rollbackBusy)
                    {
                        RunValueText.Text = "未运行";
                        RunPillText.Text = "回滚未完成";
                        RunSubText.Text = ev.Text;
                        _runPhase = RuntimePhase.Idle;
                        ApplyTheme();
                    }
                    else
                    {
                        _runPhase = RuntimePhase.Failed;
                        RunValueText.Text = "启动失败";
                        RunPillText.Text = String.IsNullOrWhiteSpace(ev.Tag) ? "未完成" : ev.Tag;
                        RunSubText.Text = ev.Text;
                        SetLogin(LoginPhase.Idle, "未登录", "本次启动未能确认授权与登录状态，请查看最近动态后重试。");
                    }
                    break;
            }
            Timer_Tick(null, EventArgs.Empty);
        }

        private void FinishLaunch(OperationResult result)
        {
            if (_closing) return;
            _busy = false;
            _rollbackBusy = false;
            SetBusyUi(false);
            if (result != null && result.Success)
            {
                if (result.ReusedExistingInstance)
                {
                    if (_runPhase != RuntimePhase.Success)
                        SetRun(RuntimePhase.Success, "运行中", "实例复用", "已定位到正在运行的 ATAS，并切换到现有窗口。");
                }
                else
                {
                    SetRun(RuntimePhase.Success, "运行中", "运行稳定", "ATAS 经典版 8.0.16.386 已启动，可以开始使用。");
                    SetLogin(LoginPhase.Authenticated, "已登录", "您已手动登录，Live · Ultra 授权已生效。");
                }
                LauncherLog.Write("ui", "launch_complete success=true reused=" + result.ReusedExistingInstance.ToString().ToLowerInvariant() + " pid=" + result.ProcessId);
            }
            else
            {
                if (_runPhase != RuntimePhase.Failed)
                {
                    SetRun(RuntimePhase.Failed, "启动失败", "未完成", "未能确认 ATAS 启动成功，请查看最近动态与日志后重试。");
                    SetLogin(LoginPhase.Idle, "未登录", "本次启动未能确认授权与登录状态，请查看最近动态后重试。");
                }
                LauncherLog.Write("ui", "launch_complete success=false code=" + (result == null ? -1 : result.Code) + " detail=" + (result == null ? "null-result" : (result.Detail ?? "")));
            }
            Timer_Tick(null, EventArgs.Empty);
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (_closing || _backend == null) return;
            int pid = 0;
            try { pid = _backend.GetRunningClassicPid(_selectedDir); } catch { }

            if (ModalLayer.Visibility == Visibility.Visible) UpdateModalRuntime(pid);
            if (_busy) return;

            if (pid <= 0)
            {
                if (_observedPid != -1)
                {
                    LauncherLog.Write("ui", "observed_pid_cleared previous_pid=" + _observedPid);
                    _observedPid = -1;
                }
                if (_runPhase == RuntimePhase.Success)
                {
                    SetRun(RuntimePhase.Idle, "未运行", "等待启动", "没有检测到运行中的 ATAS，可以随时再次一键启动。");
                        SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
                    AddActivity(new ActivityItem(DateTime.Now, "提示", "ATAS 已退出，启动器已恢复待机。", ActivityKind.Note));
                }
                else if (_runPhase == RuntimePhase.Starting || _runPhase == RuntimePhase.WaitingLogin)
                {
                    SetRun(RuntimePhase.Idle, "未运行", "等待启动", "没有检测到运行中的 ATAS，可以随时一键启动。");
                }
                return;
            }

            // An already-running instance can be observed before or after our own launch.
            if (_observedPid != pid)
            {
                _observedPid = pid;
                if (_runPhase == RuntimePhase.Idle || _runPhase == RuntimePhase.Failed)
                {
                    _runPhase = RuntimePhase.Success;
                    RunValueText.Text = "运行中";
                    RunPillText.Text = "已检测";
                    RunSubText.Text = "检测到 ATAS 经典版正在运行（PID " + pid + "）。";
                    SetLogin(LoginPhase.Idle, "未登录", "已发现运行实例；登录状态需由本次启动流程确认。");
                    LauncherLog.Write("ui", "observed_running pid=" + pid + " external=true");
                }
            }
            if (_runPhase == RuntimePhase.Starting)
            {
                RunIconRotate.Angle = (RunIconRotate.Angle + 18) % 360;
            }
        }

        private void RollbackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_backend == null || _busy) return;
            if (_editingPath) CommitManualEdit();
            string target = _selectedDir;
            if (!HasUsableTarget())
            {
                string error = "尚未找到可回滚的 ATAS 经典版目录，请先手动选择正确的安装路径。";
                _activities.Clear();
                SetRun(RuntimePhase.Failed, "无法回滚", "需要路径", error);
                AddActivity(new ActivityItem(DateTime.Now, "回滚", error, ActivityKind.Error));
                LauncherLog.Write("ui", "rollback_blocked invalid_target");
                return;
            }
            int pid = _backend.GetRunningClassicPid(target);
            _rollbackPendingDir = target;
            ModalLayer.Visibility = Visibility.Visible;
            UpdateModalRuntime(pid);
            LauncherLog.Write("ui", "rollback_confirm_opened target=" + target + " running_pid=" + pid);
        }

        private string _rollbackPendingDir;

        private void UpdateModalRuntime(int pid)
        {
            if (_busy)
            {
                ModalConfirmButton.IsEnabled = false;
                ModalRuntimeHint.Text = "正在执行操作，请稍候…";
                return;
            }
            if (pid > 0)
            {
                ModalConfirmButton.IsEnabled = false;
                ModalRuntimeHint.Text = "仍检测到 ATAS 正在运行（PID " + pid + "）。请先正常关闭主程序，并右键系统托盘图标完全退出，再回到这里确认。";
            }
            else
            {
                ModalConfirmButton.IsEnabled = true;
                ModalRuntimeHint.Text = "当前未检测到 ATAS 运行，可以继续回滚。回滚不会关闭其他程序，也不会改动官方安装脚本。";
            }
        }

        private void ModalCancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            ModalLayer.Visibility = Visibility.Collapsed;
            LauncherLog.Write("ui", "rollback_confirm_cancelled");
        }

        private void ModalConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            if (_backend == null || _busy) return;
            string target = _rollbackPendingDir ?? _selectedDir;
            int pid = _backend.GetRunningClassicPid(target);
            if (pid > 0)
            {
                UpdateModalRuntime(pid);
                return;
            }
            ModalLayer.Visibility = Visibility.Collapsed;
            BeginRollback(target);
        }

        private void BeginRollback(string target)
        {
            _busy = true;
            _rollbackBusy = true;
            SetBusyUi(true);
            _activities.Clear();
            _runPhase = RuntimePhase.Idle;
            RunValueText.Text = "未运行";
            RunPillText.Text = "回滚中";
            RunSubText.Text = "正在恢复官方授权配置，请稍候…";
                    SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
            ApplyTheme();
            LauncherLog.Write("ui", "rollback_click target=" + target);
            try { if (_operationCts != null) _operationCts.Cancel(); } catch { }
            _operationCts = new CancellationTokenSource();
            CancellationToken token = _operationCts.Token;
            Task.Run(() =>
            {
                OperationResult r = null;
                try { r = _backend.Rollback(target, HandleBackendEvent, token); }
                catch (Exception ex) { LauncherLog.Write("ui", "rollback_exception " + ex.Message); }
                if (!_closing) Dispatcher.BeginInvoke(new Action(() => FinishRollback(r)));
            });
        }

        private void FinishRollback(OperationResult result)
        {
            if (_closing) return;
            _busy = false;
            _rollbackBusy = false;
            SetBusyUi(false);
            if (result != null && result.Success)
            {
                _observedPid = -1;
                SetRun(RuntimePhase.Idle, "未运行", "等待启动", "回滚已完成，官方授权配置已恢复；历史备份与安装脚本已保留。");
                SetLogin(LoginPhase.Idle, "未登录", "登录交由您手动完成，账号与工作区由您选择。");
                if (_autoEnabled) DetectAutomatic("post_rollback");
                else RenderPath();
                LauncherLog.Write("ui", "rollback_complete success=true backups_retained=true");
            }
            else
            {
                RunValueText.Text = "未运行";
                RunPillText.Text = "回滚未完成";
                RunSubText.Text = "回滚未完成，请确认 ATAS 已完全退出、文件未被占用，然后重试。";
                _runPhase = RuntimePhase.Idle;
                ApplyTheme();
                LauncherLog.Write("ui", "rollback_complete success=false code=" + (result == null ? -1 : result.Code));
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (ModalLayer.Visibility == Visibility.Visible && !_busy)
            {
                ModalLayer.Visibility = Visibility.Collapsed;
                LauncherLog.Write("ui", "rollback_confirm_cancelled_by_escape");
                e.Handled = true;
            }
            else if (_editingPath && !_busy)
            {
                CancelManualEdit();
                e.Handled = true;
            }
        }
    }
}
