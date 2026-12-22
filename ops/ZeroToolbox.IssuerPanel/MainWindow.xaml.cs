using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ZeroToolbox.IssuerPanel.Services;
using ZeroToolbox.IssuerPanel.ViewModels;

namespace ZeroToolbox.IssuerPanel;

public partial class MainWindow : Window
{
    private enum StatusKind
    {
        Idle,
        Busy,
        Success,
        Error,
    }

    private readonly ObservableCollection<ActivityItem> _activities = new();
    private ActivityItem? _preflightActivity;
    private IssuedReceipt? _receipt;
    private CancellationTokenSource? _issuanceCancellation;
    private bool _ready;
    private bool _busy;
    private bool _isClosing;
    private bool _syncingDuration;

    public MainWindow()
    {
        InitializeComponent();
        ActivityList.ItemsSource = _activities;
        _ready = true;
        _preflightActivity = AddActivity("等待填写本次发卡参数", ActivityTone.Active);
        UpdatePathPlaceholders();
        SetStatus("等待发卡", StatusKind.Idle);
        SetResultPanel(IdleStatePanel);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // WPF Border does not clip its children to rounded corners by itself.
        RootShell.Clip = new RectangleGeometry(new Rect(0, 0, RootShell.ActualWidth, RootShell.ActualHeight), 30, 30);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _isClosing = true;
        _issuanceCancellation?.Cancel();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _issuanceCancellation?.Dispose();
        _issuanceCancellation = null;
        base.OnClosed(e);
    }

    private void HeaderArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The mouse can be released between the event and DragMove.
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void IntegerInput_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = e.Text.Any(character => character is < '0' or > '9');

    private void IntegerInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            return;
        }

        if (sender is not TextBox box || (e.Key != Key.Up && e.Key != Key.Down)) return;
        if (!int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var current)) return;
        var delta = e.Key == Key.Up ? 1 : -1;
        var maximum = ReferenceEquals(box, CountBox) ? IssuerPolicy.MaxCardCount : IssuerPolicy.MaxDurationDays;
        var next = Math.Clamp(current + delta, 1, maximum);
        box.Text = next.ToString(CultureInfo.InvariantCulture);
        box.CaretIndex = box.Text.Length;
        e.Handled = true;
    }

    private void IntegerInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) box.SelectAll();
    }

    private void NumberInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        if (ReferenceEquals(sender, CustomDaysBox) && !_syncingDuration)
        {
            // A hand-entered duration is the custom option; none of the fixed presets apply.
            Day7.IsChecked = false;
            Day30.IsChecked = false;
            Day90.IsChecked = false;
            Day365.IsChecked = false;
            PermanentOption.IsChecked = false;
        }
        UpdateStepperAvailability();
        MarkInputCorrected();
    }

    private void DurationPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _syncingDuration || sender is not RadioButton { IsChecked: true } preset) return;
        if (ReferenceEquals(preset, PermanentOption))
        {
            _syncingDuration = true;
            try
            {
                // Keep a previously entered finite value out of the request and
                // make the unlimited choice unmistakable in the form.
                CustomDaysBox.Text = "永久";
                CustomDaysBox.CaretIndex = CustomDaysBox.Text.Length;
                CustomDaysBox.IsEnabled = false;
                CustomDaysSuffix.Visibility = Visibility.Collapsed;
            }
            finally
            {
                _syncingDuration = false;
            }
            MarkInputCorrected();
            return;
        }
        var days = ReferenceEquals(preset, Day7) ? 7
            : ReferenceEquals(preset, Day90) ? 90
            : ReferenceEquals(preset, Day365) ? 365
            : 30;
        _syncingDuration = true;
        try
        {
            CustomDaysBox.Text = days.ToString(CultureInfo.InvariantCulture);
            CustomDaysBox.CaretIndex = CustomDaysBox.Text.Length;
            CustomDaysBox.IsEnabled = !_busy;
            CustomDaysSuffix.Visibility = Visibility.Visible;
        }
        finally
        {
            _syncingDuration = false;
        }
        MarkInputCorrected();
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        UpdatePathPlaceholders();
        MarkInputCorrected();
    }

    private void UpdatePathPlaceholders()
    {
        AdminPathPlaceholder.Visibility = AdminPathBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        OutputPathPlaceholder.Visibility = OutputPathBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateStepperAvailability()
    {
        var parsed = int.TryParse(CountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count);
        CountMinusButton.IsEnabled = !_busy && (!parsed || count > IssuerPolicy.MinCardCount);
        CountPlusButton.IsEnabled = !_busy && (!parsed || count < IssuerPolicy.MaxCardCount);
    }

    private void MarkInputCorrected()
    {
        if (_busy) return;
        // A previous receipt or failure belongs to the previous parameters, not the edited form.
        if (IdleStatePanel.Visibility == Visibility.Visible) return;
        _receipt = null;
        SetResultPanel(IdleStatePanel);
        SetStatus("等待发卡", StatusKind.Idle);
    }

    private void AdminBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new OpenFileDialog
        {
            Title = "选择管理员凭据文件",
            CheckFileExists = true,
            CheckPathExists = true,
            Multiselect = false,
            Filter = "管理员凭据文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FilterIndex = 1,
        };
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (Directory.Exists(documents)) dialog.InitialDirectory = documents;
        if (dialog.ShowDialog(this) != true) return;
        AdminPathBox.Text = dialog.FileName;
        AdminPathBox.CaretIndex = AdminPathBox.Text.Length;
    }

    private void OutputBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new SaveFileDialog
        {
            Title = "选择新的 CSV 保存位置",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FilterIndex = 1,
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = false,
            CreatePrompt = false,
            CheckPathExists = true,
            ValidateNames = true,
        };
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (Directory.Exists(documents)) dialog.InitialDirectory = documents;
        if (dialog.ShowDialog(this) != true) return;

        OutputPathBox.Text = dialog.FileName;
        OutputPathBox.CaretIndex = OutputPathBox.Text.Length;
        // Do not let the shell offer an overwrite. Our own validation gives the final refusal too.
        try
        {
            if (File.Exists(dialog.FileName) || Directory.Exists(dialog.FileName))
            {
                ShowInputValidationFailure(IssuerField.OutputPath,
                    "目标 CSV 已存在，拒绝覆盖。请更换文件名或保存位置。", "所选文件已存在，已拒绝覆盖");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowInputValidationFailure(IssuerField.OutputPath,
                "保存路径无效或无法访问，请重新选择。", "保存路径无法访问");
        }
    }

    private void CountMinusButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var current = int.TryParse(CountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : IssuerPolicy.MinCardCount;
        CountBox.Text = Math.Max(IssuerPolicy.MinCardCount, current - 1).ToString(CultureInfo.InvariantCulture);
        CountBox.CaretIndex = CountBox.Text.Length;
    }

    private void CountPlusButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var current = int.TryParse(CountBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : IssuerPolicy.MinCardCount - 1;
        CountBox.Text = Math.Min(IssuerPolicy.MaxCardCount, current + 1).ToString(CultureInfo.InvariantCulture);
        CountBox.CaretIndex = CountBox.Text.Length;
    }

    private bool IsPermanentSelected => PermanentOption.IsChecked == true;

    private async void GenerateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _isClosing) return;

        var durationText = CustomDaysBox.Text.Trim();
        var validation = IssuerValidator.Validate(CountBox.Text, durationText, AdminPathBox.Text, OutputPathBox.Text,
            IsPermanentSelected);
        if (!validation.IsValid)
        {
            var failure = validation.Failure!;
            ShowInputValidationFailure(failure.Field, failure.Message);
            return;
        }

        var request = validation.Request!;
        _issuanceCancellation?.Dispose();
        _issuanceCancellation = new CancellationTokenSource();
        var cancellationToken = _issuanceCancellation.Token;

        SetInputsEnabled(false);
        ShowBusyState();
        SetStatus("正在生成", StatusKind.Busy);
        StampPreflightDone();
        var callActivity = AddActivity("由 Ops 调用固定正式 Worker…", ActivityTone.Active);

        IssuanceOutcome outcome;
        try
        {
            var issuer = OpsProcessCardIssuer.CreateDefault();
            var service = new CardIssuanceService(issuer);
            outcome = await service.IssueAsync(request, cancellationToken);
        }
        catch (OpsLaunchException ex)
        {
            outcome = IssuanceOutcome.Fail(IssuanceError.OpsUnavailable, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = IssuanceOutcome.Fail(IssuanceError.Unexpected, "本次生成未完成，且未写出交付文件。请核对运行环境后再试。");
        }

        if (_isClosing) return;

        if (outcome.Success && outcome.Receipt is { } receipt)
        {
            StampCallDone(callActivity);
            AddActivity($"已写出 {receipt.Count} 张卡密至新建 CSV", ActivityTone.Done);
            AddActivity("请当场保存并交付新建的 CSV", ActivityTone.Active);
            ShowSuccess(receipt);
        }
        else
        {
            StampCallFailed(callActivity,
                outcome.Error is IssuanceError.ConnectionFailed ? "未能连接固定正式 Worker" : "本次发卡未完成，未显示任何明文");
            ShowErrorState(outcome.Message);
            SetStatus("本次未生成", StatusKind.Error);
        }

        SetInputsEnabled(true);
    }

    private void StampPreflightDone()
    {
        if (_preflightActivity is null || !_activities.Contains(_preflightActivity))
            _preflightActivity = AddActivity("参数与路径校验通过", ActivityTone.Done);
        else
        {
            _preflightActivity.Time = Now();
            _preflightActivity.Text = "参数与路径校验通过";
            _preflightActivity.Tone = ActivityTone.Done;
        }
    }

    private static void StampCallDone(ActivityItem item)
    {
        item.Time = Now();
        item.Text = "由 Ops 调用固定正式 Worker";
        item.Tone = ActivityTone.Done;
    }

    private static void StampCallFailed(ActivityItem item, string text)
    {
        item.Time = Now();
        item.Text = text;
        item.Tone = ActivityTone.Error;
    }

    private void ShowInputValidationFailure(IssuerField field, string message, string? activityText = null)
    {
        _receipt = null;
        if (_preflightActivity is not null && _activities.Contains(_preflightActivity))
        {
            _preflightActivity.Time = Now();
            _preflightActivity.Text = activityText ?? "参数未通过校验，请查看右侧提示";
            _preflightActivity.Tone = ActivityTone.Error;
        }
        ShowErrorState(message);
        SetStatus("等待修正", StatusKind.Error);
        switch (field)
        {
            case IssuerField.CredentialPath:
                AdminPathBox.Focus();
                AdminPathBox.CaretIndex = AdminPathBox.Text.Length;
                break;
            case IssuerField.Count:
                CountBox.Focus();
                CountBox.SelectAll();
                break;
            case IssuerField.DurationDays:
                CustomDaysBox.Focus();
                CustomDaysBox.SelectAll();
                break;
            case IssuerField.OutputPath:
                OutputPathBox.Focus();
                OutputPathBox.CaretIndex = OutputPathBox.Text.Length;
                break;
        }
    }

    private void ShowSuccess(IssuedReceipt receipt)
    {
        _receipt = receipt;
        SuccessCountText.Text = receipt.Count.ToString(CultureInfo.InvariantCulture);
        SuccessDurationText.Text = receipt.IsPermanent
            ? "永久"
            : receipt.DurationDays!.Value.ToString(CultureInfo.InvariantCulture);
        SuccessDurationLabel.Text = receipt.IsPermanent ? "有效" : "天有效期";
        SuccessPathText.Text = receipt.CsvPath;
        SuccessPathText.ToolTip = receipt.CsvPath;
        SetResultPanel(SuccessStatePanel);
        SetStatus($"已生成 {receipt.Count} 张", StatusKind.Success);
    }

    private void ShowBusyState()
    {
        _busy = true;
        _receipt = null;
        GenerateButtonLabel.Text = "正在生成…";
        SetResultPanel(BusyStatePanel);
    }

    private void ShowErrorState(string message)
    {
        ErrorMessageText.Text = message;
        SetResultPanel(ErrorStatePanel);
    }

    private void SetInputsEnabled(bool enabled)
    {
        _busy = !enabled;
        AdminPathBox.IsEnabled = enabled;
        AdminBrowseButton.IsEnabled = enabled;
        CountBox.IsEnabled = enabled;
        CustomDaysBox.IsEnabled = enabled && !IsPermanentSelected;
        Day7.IsEnabled = enabled;
        Day30.IsEnabled = enabled;
        Day90.IsEnabled = enabled;
        Day365.IsEnabled = enabled;
        PermanentOption.IsEnabled = enabled;
        OutputPathBox.IsEnabled = enabled;
        OutputBrowseButton.IsEnabled = enabled;
        GenerateButton.IsEnabled = enabled;
        GenerateButtonLabel.Text = enabled ? "生成卡密文件" : "正在生成…";
        UpdateStepperAvailability();
    }

    private void SetResultPanel(FrameworkElement panel)
    {
        IdleStatePanel.Visibility = ReferenceEquals(panel, IdleStatePanel) ? Visibility.Visible : Visibility.Collapsed;
        BusyStatePanel.Visibility = ReferenceEquals(panel, BusyStatePanel) ? Visibility.Visible : Visibility.Collapsed;
        SuccessStatePanel.Visibility = ReferenceEquals(panel, SuccessStatePanel) ? Visibility.Visible : Visibility.Collapsed;
        ErrorStatePanel.Visibility = ReferenceEquals(panel, ErrorStatePanel) ? Visibility.Visible : Visibility.Collapsed;
    }

    private ActivityItem AddActivity(string text, ActivityTone tone)
    {
        var item = new ActivityItem(Now(), text, tone);
        _activities.Add(item);
        while (_activities.Count > 6) _activities.RemoveAt(0);
        return item;
    }

    private static string Now() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _receipt is null) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _receipt.FolderPath,
                UseShellExecute = true,
                Verb = "open",
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            // Keep the successful receipt visible so the operator can still save and deliver the file.
            AddActivity("未能打开文件夹，请按 CSV 路径手动定位", ActivityTone.Error);
        }
    }

    private void SetStatus(string text, StatusKind kind)
    {
        StatusText.Text = text;
        var (background, border, foreground, dot) = kind switch
        {
            StatusKind.Busy => (Color.FromRgb(0xE5, 0xF3, 0xFF), Color.FromRgb(0xBC, 0xDC, 0xFB), Color.FromRgb(0x19, 0x68, 0xCD), Color.FromRgb(0x1E, 0x8F, 0xFF)),
            StatusKind.Success => (Color.FromRgb(0xE0, 0xF7, 0xEC), Color.FromRgb(0xB9, 0xE6, 0xD2), Color.FromRgb(0x19, 0x72, 0x5C), Color.FromRgb(0x22, 0xB4, 0x87)),
            StatusKind.Error => (Color.FromRgb(0xFF, 0xEF, 0xEB), Color.FromRgb(0xFF, 0xD0, 0xC5), Color.FromRgb(0xA4, 0x52, 0x45), Color.FromRgb(0xE4, 0x6C, 0x5E)),
            _ => (Color.FromRgb(0xEA, 0xF3, 0xFF), Color.FromRgb(0xCA, 0xE2, 0xFA), Color.FromRgb(0x23, 0x68, 0xC8), Color.FromRgb(0x1E, 0x8B, 0xFF)),
        };
        StatusPill.Background = new SolidColorBrush(background);
        StatusPill.BorderBrush = new SolidColorBrush(border);
        StatusText.Foreground = new SolidColorBrush(foreground);
        StatusDot.Fill = new SolidColorBrush(dot);
    }
}
